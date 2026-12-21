using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>Estado derivado de un reto (ver <see cref="ChallengeMath.GetStatus"/>).</summary>
public enum ChallengeStatus
{
    Pending,
    Active,
    Grading,
    Succeeded,
    Failed,
    Cancelled
}

/// <summary>Periodo de un reto en UTC.</summary>
public readonly record struct ChallengePeriod(DateTime StartUtc, DateTime EndUtc, DateTime SubmissionClosesUtc);

/// <summary>Sesión de una contribución: inicio y duración (se supone continua desde su inicio).</summary>
public readonly record struct SessionInterval(DateTime StartedAtUtc, int DurationSeconds);

/// <summary>
/// Cálculos puros de los retos (sin base de datos): zonas IANA, periodo, estado derivado, prorrateo de sesiones con
/// unión de intervalos y cumplimiento de metas. Todo en UTC.
/// </summary>
public static class ChallengeMath
{
    /// <summary>Días que dura un reto.</summary>
    public const int ChallengeDays = 7;

    /// <summary>Mínimo de participantes activos al llegar el inicio.</summary>
    public const int MinParticipantsAtStart = 2;

    /// <summary>
    /// Busca la zona por su id IANA (<see cref="TimeZoneInfo.TryFindSystemTimeZoneById"/>). Rechaza los id de Windows
    /// (p. ej. <c>Romance Standard Time</c>): el contrato exige IANA.
    /// </summary>
    public static bool TryFindIanaTimeZone(string? timeZoneId, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(timeZoneId)
            || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var found))
        {
            return false;
        }

        if (!found.HasIanaId && !TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZoneId, out _))
        {
            return false;
        }

        zone = found;
        return true;
    }

    /// <summary>Fecha local de <paramref name="nowUtc"/> en la zona.</summary>
    public static DateOnly LocalDate(DateTime nowUtc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(EnsureUtc(nowUtc), zone));

    /// <summary>
    /// 00:00 local de <paramref name="date"/> en UTC. Si esa hora no existe (adelanto de hora a medianoche) se usa la
    /// primera hora válida posterior; si es ambigua (retraso), <see cref="TimeZoneInfo.ConvertTimeToUtc(DateTime, TimeZoneInfo)"/>
    /// toma la hora estándar.
    /// </summary>
    public static DateTime LocalMidnightToUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Los saltos reales son de 30 min a 2 h; el tope evita un bucle infinito ante reglas anómalas.
        for (var minutes = 0; zone.IsInvalidTime(local) && minutes < 24 * 60; minutes++)
        {
            local = local.AddMinutes(1);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>
    /// <c>StartUtc</c> = 00:00 local de <paramref name="startDate"/>; <c>EndUtc</c> = 00:00 local de
    /// <paramref name="startDate"/> + 7 días (167 o 169 h con cambio de hora); cierre = fin + <paramref name="submissionWindow"/>.
    /// </summary>
    public static ChallengePeriod ComputePeriod(DateOnly startDate, TimeZoneInfo zone, TimeSpan submissionWindow)
    {
        var start = LocalMidnightToUtc(startDate, zone);
        var end = LocalMidnightToUtc(startDate.AddDays(ChallengeDays), zone);
        return new ChallengePeriod(start, end, end + submissionWindow);
    }

    /// <summary>Participantes que estaban activos al llegar el inicio: los activos y los que se fueron después.</summary>
    public static bool WasActiveAtStart(ChallengeParticipantState state, DateTime? leftAtUtc, DateTime startUtc) =>
        state == ChallengeParticipantState.Active
        || (state == ChallengeParticipantState.Left && leftAtUtc is { } left && left >= startUtc);

    /// <summary>
    /// Baja antes del inicio de quien no organiza: cuenta como un rechazo (no ve el reto y no se muestra a nadie). El
    /// organizador que sale en <c>pending</c> cancela el reto y lo sigue viendo, así que no entra aquí.
    /// </summary>
    public static bool LeftBeforeStart(
        ChallengeParticipantState state, bool isOrganizer, DateTime? leftAtUtc, DateTime startUtc) =>
        state == ChallengeParticipantState.Left && !isOrganizer && !(leftAtUtc is { } left && left >= startUtc);

    /// <summary>
    /// Estado derivado de la hora del servidor. La cancelación y la consolidación guardadas mandan. Si el inicio aún no
    /// se comprobó (<see cref="Challenge.StartSettled"/>), menos de 2 activos al inicio = cancelado. Tras el cierre y
    /// sin consolidar devuelve <see cref="ChallengeStatus.Grading"/>: el servicio consolida antes de responder.
    /// </summary>
    public static ChallengeStatus GetStatus(Challenge challenge, int activeAtStart, DateTime nowUtc)
    {
        if (challenge.CancelledAtUtc is not null)
        {
            return ChallengeStatus.Cancelled;
        }

        if (challenge.ConsolidatedAtUtc is not null)
        {
            return challenge.Succeeded == true ? ChallengeStatus.Succeeded : ChallengeStatus.Failed;
        }

        // Con el inicio ya comprobado nunca vuelve a pending (p. ej. otra instancia con el reloj algo atrasado).
        if (nowUtc < challenge.StartUtc && !challenge.StartSettled)
        {
            return ChallengeStatus.Pending;
        }

        if (!challenge.StartSettled && activeAtStart < MinParticipantsAtStart)
        {
            return ChallengeStatus.Cancelled;
        }

        return nowUtc < challenge.EndUtc ? ChallengeStatus.Active : ChallengeStatus.Grading;
    }

    /// <summary>Motivo de cancelación, incluido el derivado de <see cref="GetStatus"/> antes de guardarse.</summary>
    public static string? GetCancelReason(Challenge challenge, ChallengeStatus status) =>
        status != ChallengeStatus.Cancelled
            ? null
            : challenge.CancelReason ?? ChallengeCancelReasons.NotEnoughParticipants;

    /// <summary>Si el estado es terminal (terminado o cancelado).</summary>
    public static bool IsFinished(ChallengeStatus status) =>
        status is ChallengeStatus.Succeeded or ChallengeStatus.Failed or ChallengeStatus.Cancelled;

    /// <summary>
    /// Segundos de una sesión dentro de <c>[periodStart, periodEnd)</c>, suponiéndola continua desde su inicio
    /// (<c>[startedAtUtc, startedAtUtc + duración)</c>). Se trunca a segundos enteros.
    /// </summary>
    public static int CountedSeconds(DateTime startedAtUtc, int durationSeconds, DateTime periodStart, DateTime periodEnd)
    {
        if (durationSeconds <= 0)
        {
            return 0;
        }

        var start = EnsureUtc(startedAtUtc);
        var from = Max(start, periodStart);
        var to = Min(start.AddSeconds(durationSeconds), periodEnd);
        return to > from ? (int)((to - from).Ticks / TimeSpan.TicksPerSecond) : 0;
    }

    /// <summary>
    /// Segundos de la unión de las sesiones dentro del periodo: los solapes cuentan una sola vez y el total no supera
    /// la duración del periodo.
    /// </summary>
    public static int UnionSeconds(IEnumerable<SessionInterval> sessions, DateTime periodStart, DateTime periodEnd)
    {
        if (periodEnd <= periodStart)
        {
            return 0;
        }

        var intervals = new List<(DateTime From, DateTime To)>();
        foreach (var session in sessions)
        {
            if (session.DurationSeconds <= 0)
            {
                continue;
            }

            var start = EnsureUtc(session.StartedAtUtc);
            var from = Max(start, periodStart);
            var to = Min(start.AddSeconds(session.DurationSeconds), periodEnd);
            if (to > from)
            {
                intervals.Add((from, to));
            }
        }

        intervals.Sort((a, b) => a.From.CompareTo(b.From));

        long ticks = 0;
        DateTime? currentFrom = null;
        var currentTo = DateTime.MinValue;
        foreach (var (from, to) in intervals)
        {
            if (currentFrom is null || from > currentTo)
            {
                if (currentFrom is { } open)
                {
                    ticks += (currentTo - open).Ticks;
                }

                currentFrom = from;
                currentTo = to;
            }
            else if (to > currentTo)
            {
                currentTo = to;
            }
        }

        if (currentFrom is { } last)
        {
            ticks += (currentTo - last).Ticks;
        }

        var maxTicks = (periodEnd - periodStart).Ticks;
        return (int)(Math.Min(ticks, maxTicks) / TimeSpan.TicksPerSecond);
    }

    /// <summary>Si los segundos cumplen la meta en minutos (sin meta, no se cumple).</summary>
    public static bool IsMet(int? goalMinutes, int seconds) =>
        goalMinutes is > 0 and { } goal && seconds >= (long)goal * 60;

    public static string ToStatusName(ChallengeStatus status) => status switch
    {
        ChallengeStatus.Pending => ChallengeStatuses.Pending,
        ChallengeStatus.Active => ChallengeStatuses.Active,
        ChallengeStatus.Grading => ChallengeStatuses.Grading,
        ChallengeStatus.Succeeded => ChallengeStatuses.Succeeded,
        ChallengeStatus.Failed => ChallengeStatuses.Failed,
        ChallengeStatus.Cancelled => ChallengeStatuses.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Estado de reto desconocido.")
    };

    public static string ToStateName(ChallengeParticipantState state) => state switch
    {
        ChallengeParticipantState.Invited => ChallengeParticipantStates.Invited,
        ChallengeParticipantState.Active => ChallengeParticipantStates.Active,
        ChallengeParticipantState.Declined => ChallengeParticipantStates.Declined,
        ChallengeParticipantState.Left => ChallengeParticipantStates.Left,
        ChallengeParticipantState.Revoked => ChallengeParticipantStates.Revoked,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Estado de participante desconocido.")
    };

    private static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static DateTime Max(DateTime a, DateTime b) => a >= b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a <= b ? a : b;
}
