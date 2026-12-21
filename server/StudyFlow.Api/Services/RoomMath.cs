using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

/// <summary>Estado de una sala (ver <see cref="RoomMath.GetStatus"/>).</summary>
public enum RoomStatus
{
    Lobby,
    Running,
    Paused,
    Ended
}

public enum RoomPhaseKind
{
    None,
    Study,
    Break
}

/// <summary>Plan fijo de una sala: bloques de estudio separados por descansos (sin descanso tras el último).</summary>
public readonly record struct RoomPlan(int StudyMinutes, int BreakMinutes, int Blocks)
{
    /// <summary><c>blocks·study + (blocks−1)·break</c>.</summary>
    public int TotalMinutes => (Blocks * StudyMinutes) + (Math.Max(0, Blocks - 1) * BreakMinutes);

    public TimeSpan Total => TimeSpan.FromMinutes(TotalMinutes);
}

/// <summary>Tramo en marcha <c>[StartUtc, EndUtc)</c>; <see cref="EndUtc"/> nulo si sigue abierto.</summary>
public readonly record struct RoomRunSpan(DateTime StartUtc, DateTime? EndUtc);

/// <summary>Caducidades de una sala (ver <see cref="RoomMath.GetDerivedEnd"/>).</summary>
public readonly record struct RoomLifetimes(TimeSpan Lobby, TimeSpan PausedTimeout, TimeSpan Max)
{
    public static RoomLifetimes From(RoomsOptions options) => new(
        TimeSpan.FromHours(options.LobbyLifetimeHours),
        TimeSpan.FromMinutes(options.PausedTimeoutMinutes),
        TimeSpan.FromHours(options.MaxRoomLifetimeHours));
}

/// <summary>Fin derivado: instante exacto y motivo (<c>RoomEndReasons</c>).</summary>
public readonly record struct RoomEnd(DateTime EndedAtUtc, string Reason);

/// <summary>
/// Fase de la sala. <see cref="Block"/> empieza en 1 (0 con <see cref="RoomPhaseKind.None"/>).
/// <see cref="RemainingSeconds"/> se redondea hacia arriba y <see cref="RoomElapsedSeconds"/> hacia abajo.
/// </summary>
public readonly record struct RoomPhase(
    RoomPhaseKind Kind, int Block, int RemainingSeconds, int RoomElapsedSeconds, int TotalSeconds);

/// <summary>
/// Cálculos puros de las salas (sin base de datos): tiempo de sala, fase, fin por plan cumplido, caducidad, presencia
/// y vigencia del código. Todo en UTC; los tramos se reciben ordenados por su índice.
/// </summary>
public static class RoomMath
{
    /// <summary>Suma de los tramos; un tramo abierto cuenta hasta <paramref name="nowUtc"/> (y nada lo posterior).</summary>
    public static TimeSpan Elapsed(IReadOnlyList<RoomRunSpan> runs, DateTime nowUtc)
    {
        var total = TimeSpan.Zero;
        foreach (var run in runs)
        {
            var end = run.EndUtc is { } closed && closed < nowUtc ? closed : nowUtc;
            if (end > run.StartUtc)
            {
                total += end - run.StartUtc;
            }
        }

        return total;
    }

    /// <summary>
    /// Instante en que el tiempo de sala alcanza la duración del plan, o <c>null</c> si con los tramos actuales no se
    /// alcanza (sin iniciar o en pausa antes del final). Con un tramo abierto puede ser posterior a ahora.
    /// </summary>
    public static DateTime? CompletionInstant(RoomPlan plan, IReadOnlyList<RoomRunSpan> runs)
    {
        var remaining = plan.Total;
        foreach (var run in runs)
        {
            if (run.EndUtc is not { } end || end - run.StartUtc >= remaining)
            {
                return run.StartUtc + remaining;
            }

            remaining -= end - run.StartUtc;
        }

        return null;
    }

    /// <summary>
    /// Fin que ya ha llegado según el plan y las caducidades, o <c>null</c> si la sala sigue abierta a
    /// <paramref name="nowUtc"/>. En orden: plan cumplido (<c>completed</c>, en el instante exacto); y caducidad
    /// (<c>expired</c>): sin iniciar, a <see cref="RoomLifetimes.Lobby"/> de crearla; en pausa, a
    /// <see cref="RoomLifetimes.PausedTimeout"/> del inicio de la pausa; en marcha o en pausa, a
    /// <see cref="RoomLifetimes.Max"/> del inicio (el del primer tramo, igual a <c>StartedAtUtc</c>). Gana el que
    /// antes ocurra.
    /// </summary>
    public static RoomEnd? GetDerivedEnd(
        RoomPlan plan, DateTime createdAtUtc, IReadOnlyList<RoomRunSpan> runs, RoomLifetimes lifetimes, DateTime nowUtc)
    {
        if (runs.Count == 0)
        {
            var lobbyEnd = createdAtUtc + lifetimes.Lobby;
            return nowUtc >= lobbyEnd ? new RoomEnd(lobbyEnd, RoomEndReasons.Expired) : null;
        }

        var maxEnd = runs[0].StartUtc + lifetimes.Max;
        var expiry = runs[^1].EndUtc is { } pausedAt ? Min(pausedAt + lifetimes.PausedTimeout, maxEnd) : maxEnd;
        if (CompletionInstant(plan, runs) is { } completion && completion <= nowUtc && completion <= expiry)
        {
            return new RoomEnd(completion, RoomEndReasons.Completed);
        }

        return nowUtc >= expiry ? new RoomEnd(expiry, RoomEndReasons.Expired) : null;
    }

    public static RoomStatus GetStatus(bool ended, IReadOnlyList<RoomRunSpan> runs)
    {
        if (ended)
        {
            return RoomStatus.Ended;
        }

        if (runs.Count == 0)
        {
            return RoomStatus.Lobby;
        }

        return runs[^1].EndUtc is null ? RoomStatus.Running : RoomStatus.Paused;
    }

    /// <summary>
    /// Fase para un tiempo de sala. En <c>lobby</c> y <c>ended</c> (o con el plan cumplido) es <see cref="RoomPhaseKind.None"/>
    /// con bloque 0 y sin tiempo restante; en <c>running</c> y <c>paused</c>, estudio o descanso del bloque en curso.
    /// </summary>
    public static RoomPhase GetPhase(RoomPlan plan, RoomStatus status, TimeSpan elapsed)
    {
        var total = plan.Total;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed > total)
        {
            elapsed = total;
        }

        var totalSeconds = (int)(total.Ticks / TimeSpan.TicksPerSecond);
        var elapsedSeconds = (int)(elapsed.Ticks / TimeSpan.TicksPerSecond);
        if (status is RoomStatus.Lobby or RoomStatus.Ended || elapsed >= total)
        {
            return new RoomPhase(RoomPhaseKind.None, 0, 0, elapsedSeconds, totalSeconds);
        }

        var study = TimeSpan.FromMinutes(plan.StudyMinutes);
        var cycle = study + TimeSpan.FromMinutes(plan.BreakMinutes);
        var index = (int)(elapsed.Ticks / cycle.Ticks);
        var offset = elapsed - (cycle * index);
        return offset < study
            ? new RoomPhase(RoomPhaseKind.Study, index + 1, CeilingSeconds(study - offset), elapsedSeconds, totalSeconds)
            : new RoomPhase(RoomPhaseKind.Break, index + 1, CeilingSeconds(cycle - offset), elapsedSeconds, totalSeconds);
    }

    /// <summary>Conectado si el último latido tiene menos de <paramref name="timeout"/>.</summary>
    public static bool IsConnected(DateTime? lastSeenUtc, DateTime nowUtc, TimeSpan timeout) =>
        lastSeenUtc is { } seen && nowUtc - seen < timeout;

    /// <summary>
    /// <c>disconnected</c> sin latido reciente; si no, <c>studying</c> o <c>resting</c> según la fase de una sala en
    /// marcha y <c>waiting</c> en <c>lobby</c>, <c>paused</c> y <c>ended</c>.
    /// </summary>
    public static string GetPresence(RoomStatus status, RoomPhaseKind phase, bool connected)
    {
        if (!connected)
        {
            return RoomPresences.Disconnected;
        }

        if (status != RoomStatus.Running)
        {
            return RoomPresences.Waiting;
        }

        return phase == RoomPhaseKind.Break ? RoomPresences.Resting : RoomPresences.Studying;
    }

    /// <summary>
    /// Caducidad de un código creado o regenerado a <paramref name="nowUtc"/>: su vigencia, sin pasar del fin más
    /// tardío posible de la sala (<see cref="LatestEnd"/>).
    /// </summary>
    public static DateTime CodeExpiresAt(DateTime nowUtc, DateTime createdAtUtc, TimeSpan codeLifetime, RoomLifetimes lifetimes) =>
        Min(nowUtc + codeLifetime, LatestEnd(createdAtUtc, lifetimes));

    /// <summary>
    /// Fin más tardío posible de una sala: iniciada al final del <c>lobby</c> y con el tope desde el inicio
    /// (creación + <see cref="RoomLifetimes.Lobby"/> + <see cref="RoomLifetimes.Max"/>).
    /// </summary>
    public static DateTime LatestEnd(DateTime createdAtUtc, RoomLifetimes lifetimes) =>
        createdAtUtc + lifetimes.Lobby + lifetimes.Max;

    public static string ToStatusName(RoomStatus status) => status switch
    {
        RoomStatus.Lobby => RoomStatuses.Lobby,
        RoomStatus.Running => RoomStatuses.Running,
        RoomStatus.Paused => RoomStatuses.Paused,
        _ => RoomStatuses.Ended
    };

    public static string ToPhaseKindName(RoomPhaseKind kind) => kind switch
    {
        RoomPhaseKind.Study => RoomPhaseKinds.Study,
        RoomPhaseKind.Break => RoomPhaseKinds.Break,
        _ => RoomPhaseKinds.None
    };

    private static int CeilingSeconds(TimeSpan value) =>
        (int)((value.Ticks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond);

    private static DateTime Min(DateTime a, DateTime b) => a <= b ? a : b;
}
