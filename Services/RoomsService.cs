using System.Text.Json;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>
/// Singleton a propósito: sigue la sala en la que está la persona (una como máximo), el desfase de reloj con el servidor y el
/// último estado conocido, y serializa los cambios de la participación guardada en SQLite (<see cref="ActiveRoomSession"/>).
/// <para>
/// Concurrencia: <see cref="_sync"/> solo protege lecturas y escrituras cortas en memoria; <see cref="_opLock"/> serializa las
/// secuencias que tocan SQLite (cargar, guardar y finalizar), nunca una petición HTTP. Los avisos tras finalizar
/// (<see cref="StudySessionService.AnnounceFinishedSessionAsync"/>) y <see cref="StateChanged"/> se lanzan fuera de los dos.
/// </para>
/// <para>
/// Tiempo: las fechas de la sala y de la pertenencia son del servidor. Entre respuestas, la hora del servidor se estima con la
/// hora local más <see cref="ClockOffset"/>.
/// </para>
/// </summary>
public sealed class RoomsService : IRoomsService, IRoomSignals, IAccountSignOutHook, IDisposable
{
    private static readonly string[] KnownFields =
        [RoomFields.StudyMinutes, RoomFields.BreakMinutes, RoomFields.Blocks, RoomFields.Total, RoomFields.Code, RoomFields.GoalId];

    /// <summary>Claves del servidor con otro nombre en la app (la duración total llega como «plan»).</summary>
    private static readonly Dictionary<string, string> FieldAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["plan"] = RoomFields.Total
    };

    /// <summary>La hora de la última respuesta se guarda en SQLite como mucho con este retraso (no en cada latido).</summary>
    private static readonly TimeSpan ContactPersistInterval = TimeSpan.FromMinutes(1);

    private readonly Conexion _api;
    private readonly IAuthenticatedApiCaller _caller;
    private readonly DBManager _db;
    private readonly StudySessionService _session;
    private readonly ActiveRoomGate _gate;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomsService> _logger;
    private readonly IPendingRoomLeaveStore _pendingLeave;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _opLock = new(1, 1);

    private readonly Lock _sync = new();
    // Estado protegido por _sync.
    private bool _loaded;
    private Tracked? _tracked;
    private bool _dirty;
    private RoomState? _state;
    private TimeSpan _offset;
    private bool _connectionLost;
    private RememberedCode? _code;
    private RoomFinishSummary? _lastFinished;
    private bool _disposed;
    // Hora del servidor de la última respuesta guardada en la fila (UpdatedAtUtc).
    private DateTime _persistedContactUtc;

    private int _recovering;
    // Entradas (crear o unirse) en curso que reservan la compuerta.
    private int _entering;

    /// <summary>Participación seguida en este dispositivo (copia en memoria de la fila de SQLite).</summary>
    /// <param name="LastServerUtc">
    /// Hora del servidor de la última respuesta correcta de la sala (en SQLite, <see cref="ActiveRoomSession.UpdatedAtUtc"/>):
    /// si después resulta que ya no se está en ella (expulsión, bloqueo), la pertenencia se cierra en ese instante.
    /// </param>
    private sealed record Tracked(Guid RoomId, Guid AccountId, string GoalId, DateTime JoinedAtUtc,
        IReadOnlyList<RoomInterval> Membership, RoomPlan Plan, IReadOnlyList<RoomInterval> Runs, DateTime? RoomEndedAtUtc,
        DateTime LastServerUtc);

    /// <summary>Código en claro de la sala (solo en memoria), válido mientras no cambie su caducidad.</summary>
    private sealed record RememberedCode(Guid RoomId, string Code, DateTimeOffset ExpiresAtUtc);

    /// <param name="pendingLeave">Salida pendiente de enviar (salir sin red); por defecto, solo en memoria.</param>
    public RoomsService(Conexion api, IAuthenticatedApiCaller caller, DBManager db, StudySessionService session,
        ActiveRoomGate gate, TimeProvider time, ILogger<RoomsService> logger, IPendingRoomLeaveStore? pendingLeave = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _caller = caller;
        _db = db;
        _session = session;
        _gate = gate;
        _time = time;
        _logger = logger;
        _pendingLeave = pendingLeave ?? new InMemoryPendingRoomLeaveStore();
        _caller.AccountChanged += OnAccountChanged;
    }

    public event EventHandler? StateChanged;

    // ---------- Estado ----------

    public RoomState? Current { get { lock (_sync) return _state; } }

    public bool HasActiveRoom { get { lock (_sync) return _tracked is not null; } }

    public bool IsConnectionLost { get { lock (_sync) return _connectionLost; } }

    public TimeSpan ClockOffset { get { lock (_sync) return _offset; } }

    public RoomFinishSummary? LastFinished { get { lock (_sync) return _lastFinished; } }

    public RoomPhase CurrentPhase
    {
        get
        {
            RoomState? state;
            lock (_sync) state = _state;
            return PhaseOf(state, ServerNow());
        }
    }

    public TimeSpan MyStudiedTime
    {
        get
        {
            Tracked? tracked;
            lock (_sync) tracked = _tracked;
            if (tracked is null) return TimeSpan.Zero;
            var end = EffectiveEnd(tracked, ServerNow());
            return tracked.Plan.GetStudiedTime(tracked.Membership, tracked.Runs, end);
        }
    }

    public void ClearLastFinished()
    {
        lock (_sync) _lastFinished = null;
    }

    private static RoomPhase PhaseOf(RoomState? state, DateTime serverNow)
    {
        if (state is null) return RoomPhase.None(TimeSpan.Zero, TimeSpan.Zero);
        var total = state.Plan.Total;
        switch (state.Status)
        {
            case RoomStatus.Lobby:
                return RoomPhase.None(TimeSpan.Zero, total);
            case RoomStatus.Ended:
                var elapsed = RoomPlan.GetRoomElapsed(state.Runs, state.EndedAtUtc?.UtcDateTime ?? serverNow);
                return RoomPhase.None(elapsed < total ? elapsed : total, total);
            default:
                return state.Plan.GetPhase(state.Runs, serverNow);
        }
    }

    // ---------- Entrar ----------

    public async Task<RoomsResult<RoomState>> CreateRoomAsync(RoomPlan plan, string goalId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(goalId);
        var planErrors = RoomPlan.Validate(plan.StudyMinutes, plan.BreakMinutes, plan.Blocks);
        if (planErrors.Count > 0)
            return RoomsResult<RoomState>.From(Invalid(planErrors.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)new[] { e.Value })));

        var request = new CreateRoomRequest(plan.StudyMinutes, plan.BreakMinutes, plan.Blocks);
        return await GuardedEnterAsync(goalId, (token, ct) => _api.CreateRoomAsync(token, request, ct), "crear sala", cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RoomsResult<RoomState>> JoinAsync(string code, string goalId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(goalId);
        var normalized = FriendRules.NormalizeInvitationCode(code);
        if (FriendRules.ValidateInvitationCode(normalized) is { } message)
            return RoomsResult<RoomState>.From(Invalid(new Dictionary<string, IReadOnlyList<string>> { [RoomFields.Code] = new[] { message } }));

        return await GuardedEnterAsync(goalId, (token, ct) => _api.JoinRoomAsync(token, normalized, ct), "unirse a sala", cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Crear o unirse con la compuerta reservada desde antes de la llamada HTTP: mientras tanto no se puede iniciar una sesión
    /// local. Si no se acaba siguiendo ninguna sala, la reserva se libera.
    /// </summary>
    private async Task<RoomsResult<RoomState>> GuardedEnterAsync(string goalId, Func<string, CancellationToken, Task<RoomDto>> call,
        string operation, CancellationToken cancellationToken)
    {
        if (_session.HasStarted) return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.LocalSessionActive));
        if (!await EnsureLoadedAsync().ConfigureAwait(false))
            return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.LocalStorageFailed));
        if (HasActiveRoom) return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.AlreadyInRoom));

        Interlocked.Increment(ref _entering);
        if (_gate.Set(true)) _session.NotifyRoomStateChanged();
        try
        {
            if (await CheckCanEnterAsync(goalId).ConfigureAwait(false) is { } blocked) return RoomsResult<RoomState>.From(blocked);
            // Una salida hecha sin red se comunica antes: si no, el servidor respondería room_limit.
            await FlushPendingLeaveAsync(null, cancellationToken).ConfigureAwait(false);
            return await EnterAsync(goalId, call, operation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.Decrement(ref _entering) == 0 && !HasActiveRoom && _gate.Set(false)) _session.NotifyRoomStateChanged();
        }
    }

    /// <summary>
    /// null si se puede crear o unirse; si no, el motivo. Se llama con la compuerta ya reservada: una sesión local iniciada
    /// antes de reservarla se detecta aquí, y después ya no se puede iniciar.
    /// </summary>
    private async Task<RoomsResult?> CheckCanEnterAsync(string goalId)
    {
        if (_session.HasStarted) return RoomsResult.Failure(RoomsResultStatus.LocalSessionActive);
        if (HasActiveRoom) return RoomsResult.Failure(RoomsResultStatus.AlreadyInRoom);
        StudyGoal? goal;
        try
        {
            goal = await _db.GetGoalAsync(goalId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo leer el objetivo elegido para la sala.");
            return RoomsResult.Failure(RoomsResultStatus.LocalStorageFailed);
        }
        if (goal is not { IsActive: true })
            return new RoomsResult
            {
                Status = RoomsResultStatus.GoalNotAvailable,
                FieldErrors = new Dictionary<string, IReadOnlyList<string>> { [RoomFields.GoalId] = new[] { AppResources.RoomMessages_GoalNotAvailable } }
            };
        return null;
    }

    private async Task<RoomsResult<RoomState>> EnterAsync(string goalId, Func<string, CancellationToken, Task<RoomDto>> call,
        string operation, CancellationToken cancellationToken)
    {
        var before = UtcNow();
        var result = await _caller.CallAuthenticatedAsync(call, cancellationToken).ConfigureAwait(false);
        var after = UtcNow();
        if (!result.IsSuccess) return RoomsResult<RoomState>.From(MapFailure(result, operation));
        if (ToState(result.Value!) is not { } state) return UnknownValues(operation);

        var dto = result.Value!;
        var accountId = result.AccountId!.Value;
        var serverNow = SharingApiDates.AsUtc(dto.ServerNowUtc);
        RoomFinishSummary? previous = null;
        RoomFinishSummary? finished = null;
        var stored = true;
        await _opLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (!IsCurrentAccountLocked(accountId)) return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.AccountChanged));
            }
            // Solo si otra entrada se coló durante la llamada: esa participación se cierra antes de seguir la nueva.
            if (HasActiveRoom) previous = (await FinalizeLockedAsync(RoomFinishReason.Stale, null).ConfigureAwait(false)).Summary;

            var tracked = new Tracked(dto.Id, accountId, goalId, serverNow, new[] { new RoomInterval(serverNow, null) }, state.Plan,
                state.Runs, state.IsEnded ? state.EndedAtUtc?.UtcDateTime ?? serverNow : null, serverNow);
            lock (_sync)
            {
                _tracked = tracked;
                _dirty = true;
                _loaded = true;
                _offset = Offset(serverNow, before, after);
                _connectionLost = false;
                state = RememberCodeLocked(state) with { GoalId = goalId };
                _state = state;
            }
            if (_gate.Set(true)) _session.NotifyRoomStateChanged();
            // Se ha vuelto a entrar en la sala de una salida pendiente: ya no hay que enviarla.
            if (_pendingLeave.Get() is { } pending && pending.RoomId == dto.Id) _pendingLeave.Clear();
            stored = await PersistLockedAsync().ConfigureAwait(false);
            if (state.IsEnded) finished = (await FinalizeLockedAsync(RoomFinishReason.RoomEnded, state.EndReason).ConfigureAwait(false)).Summary;
        }
        finally
        {
            _opLock.Release();
        }

        await AnnounceAsync(previous).ConfigureAwait(false);
        await AnnounceAsync(finished).ConfigureAwait(false);
        RaiseStateChanged();
        if (_session.HasStarted) _logger.LogWarning("Se inició una sesión local mientras se entraba en una sala.");
        return stored
            ? RoomsResult<RoomState>.Ok(state, finished)
            : new RoomsResult<RoomState> { Status = RoomsResultStatus.LocalStorageFailed, Value = state, Finished = finished };
    }

    // ---------- Consultas y acciones ----------

    public async Task<RoomsResult<RoomState?>> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        if (!await EnsureLoadedAsync().ConfigureAwait(false))
            return RoomsResult<RoomState?>.From(RoomsResult.Failure(RoomsResultStatus.LocalStorageFailed));

        // Una salida hecha sin red va antes: si no, el servidor seguiría devolviendo esa sala como abierta.
        var pending = await FlushPendingLeaveAsync(null, cancellationToken).ConfigureAwait(false);

        // Siempre se pregunta al servidor: él decide si la sala sigue abierta (lobby 24 h, iniciada 6 h). El límite local solo
        // se aplica si no se le puede consultar.
        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        RoomFinishSummary? finished = null;
        var before = UtcNow();
        var result = tracked is not null
            ? await _caller.CallAuthenticatedAsync(tracked.AccountId, (token, ct) => _api.GetCurrentRoomAsync(token, ct), cancellationToken).ConfigureAwait(false)
            : await _caller.CallAuthenticatedAsync((token, ct) => _api.GetCurrentRoomAsync(token, ct), cancellationToken).ConfigureAwait(false);
        var after = UtcNow();
        if (!result.IsSuccess)
        {
            var failure = await HandleFailureAsync(result, tracked?.RoomId ?? Guid.Empty, tracked is not null, "sala actual").ConfigureAwait(false);
            if (failure.Finished is null && tracked is not null && IsUnreachable(failure.Status))
            {
                var expiry = RoomLimits.OfflineExpiry(tracked.JoinedAtUtc, tracked.Runs);
                if (ServerNow() > expiry)
                {
                    _logger.LogInformation("Sin poder consultar al servidor, la sala guardada superó su límite local; se finaliza.");
                    finished = await FinalizeAsync(RoomFinishReason.Stale, null, tracked.RoomId, expiry).ConfigureAwait(false);
                }
            }
            return RoomsResult<RoomState?>.From(failure with { Finished = failure.Finished ?? finished });
        }

        var dto = result.Value;
        if (dto is not null && pending is not null && dto.Id == pending.RoomId && pending.AccountId == result.AccountId &&
            tracked?.RoomId != dto.Id)
        {
            // La salida pendiente no se pudo enviar todavía: esa sala ya se dejó en este dispositivo y no se muestra.
            ForgetUntrackedState(dto.Id);
            dto = null;
        }
        if (tracked is not null && (dto is null || dto.Id != tracked.RoomId))
        {
            // El servidor ya no la cuenta como abierta para esta cuenta: se pide su estado final (una sala terminada responde al
            // latido durante 7 días) para cerrar la pertenencia en el instante en que terminó.
            var final = await RoomCallAsync(tracked.RoomId, "estado final de sala",
                (token, ct) => _api.SendRoomPresenceAsync(token, tracked.RoomId, ct), RoomFinishReason.NotAvailable,
                cancellationToken).ConfigureAwait(false);
            finished ??= final.Finished ?? await FinalizeAsync(RoomFinishReason.NotAvailable, null, tracked.RoomId).ConfigureAwait(false);
        }

        if (dto is null)
        {
            ForgetUntrackedState(null);
            RaiseStateChanged();
            return RoomsResult<RoomState?>.Ok(null, finished);
        }
        var applied = await ApplyRoomAsync(dto, result.AccountId!.Value, before, after, null, "sala actual").ConfigureAwait(false);
        return new RoomsResult<RoomState?>
        {
            Status = applied.Status, RetryAfter = applied.RetryAfter, FieldErrors = applied.FieldErrors, Value = applied.Value,
            Finished = applied.Finished ?? finished
        };
    }

    public Task<RoomsResult<RoomState>> RefreshAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "latido de sala", (token, ct) => _api.SendRoomPresenceAsync(token, roomId, ct), null, cancellationToken);

    public Task<RoomsResult<RoomState>> StartAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "iniciar sala", (token, ct) => _api.StartRoomAsync(token, roomId, ct), null, cancellationToken);

    public Task<RoomsResult<RoomState>> PauseAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "pausar sala", (token, ct) => _api.PauseRoomAsync(token, roomId, ct), null, cancellationToken);

    public Task<RoomsResult<RoomState>> ResumeAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "reanudar sala", (token, ct) => _api.ResumeRoomAsync(token, roomId, ct), null, cancellationToken);

    public Task<RoomsResult<RoomState>> EndAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "terminar sala", (token, ct) => _api.EndRoomAsync(token, roomId, ct), null, cancellationToken);

    public Task<RoomsResult<RoomState>> LeaveAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "salir de sala", (token, ct) => _api.LeaveRoomAsync(token, roomId, ct), RoomFinishReason.Left,
            cancellationToken);

    public async Task<RoomsResult> LeaveLocallyAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(roomId, nameof(roomId));
        cancellationToken.ThrowIfCancellationRequested();
        if (!await EnsureLoadedAsync().ConfigureAwait(false)) return RoomsResult.Failure(RoomsResultStatus.LocalStorageFailed);
        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        if (tracked is null || tracked.RoomId != roomId) return RoomsResult.Failure(RoomsResultStatus.NotFound);

        var pending = new PendingRoomLeave(roomId, tracked.AccountId);
        _pendingLeave.Set(pending);
        var finished = await FinalizeAsync(RoomFinishReason.Left, null, roomId).ConfigureAwait(false);
        if (finished is not null) return new RoomsResult { Status = RoomsResultStatus.Success, Finished = finished };

        // SQLite falló: la participación sigue contando aquí, así que tampoco se sale en el servidor.
        if (_pendingLeave.Get() == pending) _pendingLeave.Clear();
        return RoomsResult.Failure(HasActiveRoom ? RoomsResultStatus.LocalStorageFailed : RoomsResultStatus.NotFound);
    }

    /// <summary>
    /// Antes de cerrar sesión o cambiar de cuenta (lo llama <see cref="AccountService"/> con el token aún válido): sale de la
    /// sala de esa cuenta en el servidor y finaliza la participación local; si no hay red, la salida queda pendiente para
    /// cuando esa cuenta vuelva a entrar. También intenta enviar una salida pendiente de esa cuenta.
    /// </summary>
    public async Task BeforeSignOutAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (!await EnsureLoadedAsync().ConfigureAwait(false)) return;
        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        if (tracked is not null && tracked.AccountId == accountId)
        {
            var roomId = tracked.RoomId;
            RoomsResult? result = null;
            try
            {
                result = await RoomCallAsync(roomId, "salir de sala al cerrar sesión",
                    (token, ct) => _api.LeaveRoomAsync(token, roomId, ct), RoomFinishReason.AccountChanged, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Salir de la sala al cerrar sesión superó el tiempo máximo; se cierra en local.");
            }

            bool stillTracked;
            lock (_sync) stillTracked = _tracked?.RoomId == roomId;
            if (stillTracked)
            {
                PendingRoomLeave? pending = null;
                if (result is null || IsUnreachable(result.Status))
                {
                    pending = new PendingRoomLeave(roomId, accountId);
                    _pendingLeave.Set(pending);
                }
                await FinalizeAsync(RoomFinishReason.AccountChanged, null, roomId).ConfigureAwait(false);
                UndoPendingLeaveIfStillTracked(pending, roomId);
            }
        }

        try
        {
            await FlushPendingLeaveAsync(accountId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("La salida pendiente se enviará cuando esa cuenta vuelva a entrar.");
        }
    }

    /// <summary>
    /// La sesión de esa cuenta ya no vale en el servidor (se cambió la contraseña): sin llamar a la API, la salida de su sala
    /// queda pendiente (se envía cuando esa cuenta vuelva a entrar) y la participación local se finaliza.
    /// </summary>
    public async Task OnSessionRevokedAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (!await EnsureLoadedAsync().ConfigureAwait(false)) return;
        cancellationToken.ThrowIfCancellationRequested();
        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        if (tracked is null || tracked.AccountId != accountId) return;
        var pending = new PendingRoomLeave(tracked.RoomId, accountId);
        _pendingLeave.Set(pending);
        await FinalizeAsync(RoomFinishReason.AccountChanged, null, tracked.RoomId).ConfigureAwait(false);
        if (UndoPendingLeaveIfStillTracked(pending, tracked.RoomId))
            _logger.LogWarning("Sesión revocada en el servidor, pero no se pudo cerrar la sala en local; sigue activa aquí.");
        else _logger.LogInformation("Sesión revocada en el servidor: la salida de la sala queda pendiente.");
    }

    /// <summary>
    /// Si SQLite falló al finalizar y la sala sigue activa aquí, la participación sigue contando: tampoco se sale en el
    /// servidor (como en <see cref="LeaveLocallyAsync"/>). Devuelve si la sala sigue activa.
    /// </summary>
    private bool UndoPendingLeaveIfStillTracked(PendingRoomLeave? pending, Guid roomId)
    {
        bool stillTracked;
        lock (_sync) stillTracked = _tracked?.RoomId == roomId;
        if (!stillTracked) return false;
        if (pending is not null && _pendingLeave.Get() == pending) _pendingLeave.Clear();
        return true;
    }

    /// <summary>
    /// Envía la salida pendiente (salir sin red) si es de la cuenta con sesión (y de <paramref name="accountId"/> si se
    /// indica). Se descarta al confirmarse o si el servidor dice que la sala ya no existe o terminó. Devuelve la que sigue
    /// pendiente, o null. No lanza por red.
    /// </summary>
    private async Task<PendingRoomLeave?> FlushPendingLeaveAsync(Guid? accountId, CancellationToken cancellationToken)
    {
        var pending = _pendingLeave.Get();
        if (pending is null) return null;
        if ((accountId is { } expected && expected != pending.AccountId) || _caller.CurrentAccountId != pending.AccountId)
            return pending;

        var result = await _caller.CallAuthenticatedAsync(pending.AccountId,
            (token, ct) => _api.LeaveRoomAsync(token, pending.RoomId, ct), cancellationToken).ConfigureAwait(false);
        var done = result.IsSuccess ||
                   MapFailure(result, "salida pendiente de sala").Status is RoomsResultStatus.NotFound or RoomsResultStatus.InvalidState;
        if (!done) return pending;
        if (_pendingLeave.Get() == pending) _pendingLeave.Clear();
        _logger.LogInformation("Salida de sala pendiente comunicada al servidor.");
        return null;
    }

    private static bool IsUnreachable(RoomsResultStatus status) =>
        status is RoomsResultStatus.NoNetwork or RoomsResultStatus.ServerUnavailable or RoomsResultStatus.ServerNotConfigured;

    public Task<RoomsResult<RoomState>> RegenerateCodeAsync(Guid roomId, CancellationToken cancellationToken = default) =>
        RoomCallAsync(roomId, "regenerar código de sala", (token, ct) => _api.RegenerateRoomCodeAsync(token, roomId, ct), null,
            cancellationToken);

    public Task<RoomsResult<RoomState>> RemoveParticipantAsync(Guid roomId, Guid accountId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(accountId, nameof(accountId));
        return RoomCallAsync(roomId, "expulsar de sala", (token, ct) => _api.RemoveRoomParticipantAsync(token, roomId, accountId, ct),
            null, cancellationToken);
    }

    /// <param name="finishAs">Cierra la participación aunque la sala siga abierta (salir); null solo la cierra si terminó.</param>
    private async Task<RoomsResult<RoomState>> RoomCallAsync(Guid roomId, string operation,
        Func<string, CancellationToken, Task<RoomDto>> call, RoomFinishReason? finishAs, CancellationToken cancellationToken)
    {
        ThrowIfEmpty(roomId, nameof(roomId));
        if (!await EnsureLoadedAsync().ConfigureAwait(false))
            return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.LocalStorageFailed));

        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        var tracking = tracked?.RoomId == roomId;
        var before = UtcNow();
        var result = tracking
            ? await _caller.CallAuthenticatedAsync(tracked!.AccountId, call, cancellationToken).ConfigureAwait(false)
            : await _caller.CallAuthenticatedAsync(call, cancellationToken).ConfigureAwait(false);
        var after = UtcNow();
        if (!result.IsSuccess)
            return RoomsResult<RoomState>.From(await HandleFailureAsync(result, roomId, tracking, operation).ConfigureAwait(false));
        return await ApplyRoomAsync(result.Value!, result.AccountId!.Value, before, after, finishAs, operation).ConfigureAwait(false);
    }

    /// <summary>
    /// Fallo de una llamada sobre una sala. Si era la sala seguida: un 404 la finaliza (expulsión o sala desaparecida), lo mismo
    /// que quedarse sin sesión o con otra cuenta; sin red o servidor se conserva y se marca <see cref="IsConnectionLost"/>.
    /// </summary>
    private async Task<RoomsResult> HandleFailureAsync<T>(AuthenticatedCallResult<T> result, Guid roomId, bool tracking, string operation)
    {
        var failure = MapFailure(result, operation);
        RoomFinishReason? reason = failure.Status switch
        {
            RoomsResultStatus.NotFound when tracking => RoomFinishReason.NotAvailable,
            RoomsResultStatus.AccountChanged when tracking && result.IsAccountMismatch => RoomFinishReason.AccountChanged,
            RoomsResultStatus.NotSignedIn or RoomsResultStatus.SessionExpired when tracking => RoomFinishReason.AccountChanged,
            _ => null
        };
        if (reason is { } r)
        {
            var finished = await FinalizeAsync(r, null, roomId).ConfigureAwait(false);
            return failure with { Finished = finished };
        }

        if (failure.Status == RoomsResultStatus.NotFound)
        {
            ForgetUntrackedState(roomId);
        }
        else if (failure.Status is RoomsResultStatus.NoNetwork or RoomsResultStatus.ServerUnavailable)
        {
            bool changed;
            lock (_sync)
            {
                var concerns = tracking || _state?.Id == roomId || (roomId == Guid.Empty && _tracked is not null);
                changed = concerns && !_connectionLost;
                if (concerns) _connectionLost = true;
            }
            if (changed) RaiseStateChanged();
        }
        return failure;
    }

    /// <summary>
    /// Aplica una respuesta: estado, desfase y, si es la sala seguida, sus tramos (se guardan si cambian). Si la sala terminó, o
    /// con <paramref name="finishAs"/>, finaliza la participación.
    /// </summary>
    private async Task<RoomsResult<RoomState>> ApplyRoomAsync(RoomDto dto, Guid accountId, DateTime before, DateTime after,
        RoomFinishReason? finishAs, string operation)
    {
        if (ToState(dto) is not { } state) return UnknownValues(operation);
        var serverNow = SharingApiDates.AsUtc(dto.ServerNowUtc);
        RoomFinishSummary? finished = null;
        var stored = true;
        await _opLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            Tracked? tracked;
            lock (_sync)
            {
                if (!IsCurrentAccountLocked(accountId)) return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.AccountChanged));
                tracked = _tracked?.RoomId == dto.Id ? _tracked : null;
                _offset = Offset(serverNow, before, after);
                _connectionLost = false;
                state = RememberCodeLocked(state) with { GoalId = tracked?.GoalId };
                _state = state;
                if (tracked is not null)
                {
                    var endedAt = state.IsEnded ? state.EndedAtUtc?.UtcDateTime ?? serverNow : tracked.RoomEndedAtUtc;
                    // Última respuesta en la que se seguía dentro (no la que confirma que ya no se está).
                    var contact = finishAs == RoomFinishReason.NotAvailable || serverNow < tracked.LastServerUtc
                        ? tracked.LastServerUtc
                        : serverNow;
                    var changed = !tracked.Runs.SequenceEqual(state.Runs) || endedAt != tracked.RoomEndedAtUtc;
                    if (changed || contact != tracked.LastServerUtc)
                    {
                        _tracked = tracked with { Runs = state.Runs, RoomEndedAtUtc = endedAt, LastServerUtc = contact };
                        if (changed || contact - _persistedContactUtc >= ContactPersistInterval) _dirty = true;
                    }
                }
            }

            if (tracked is not null)
            {
                stored = await PersistLockedAsync().ConfigureAwait(false);
                if (state.IsEnded || finishAs is not null)
                {
                    var reason = state.IsEnded && finishAs is null or RoomFinishReason.NotAvailable ? RoomFinishReason.RoomEnded : finishAs!.Value;
                    var outcome = await FinalizeLockedAsync(reason, state.EndReason).ConfigureAwait(false);
                    finished = outcome.Summary;
                    stored &= outcome.Ok;
                }
            }
            else if (state.IsEnded || finishAs is not null)
            {
                // Sala no seguida en este dispositivo: no hay nada que guardar; se deja de mostrar.
                lock (_sync) if (_state?.Id == dto.Id) _state = null;
            }
        }
        finally
        {
            _opLock.Release();
        }

        await AnnounceAsync(finished).ConfigureAwait(false);
        RaiseStateChanged();
        return stored
            ? RoomsResult<RoomState>.Ok(state, finished)
            : new RoomsResult<RoomState> { Status = RoomsResultStatus.LocalStorageFailed, Value = state, Finished = finished };
    }

    /// <summary>Quita el estado mostrado si es de una sala no seguida (la de <paramref name="roomId"/>, o cualquiera con null).</summary>
    private void ForgetUntrackedState(Guid? roomId)
    {
        lock (_sync)
        {
            if (_state is { } state && _tracked?.RoomId != state.Id && (roomId is null || state.Id == roomId)) _state = null;
        }
    }

    // ---------- Recuperación y cambio de cuenta ----------

    public async Task RecoverAsync(CancellationToken cancellationToken = default)
    {
        if (!await EnsureLoadedAsync().ConfigureAwait(false)) return;
        if (!HasActiveRoom)
        {
            await FlushPendingLeaveAsync(null, cancellationToken).ConfigureAwait(false);
            return;
        }
        var result = await GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Recuperación de la sala guardada: {Status} (finalizada: {Finished}).", result.Status, result.Finished is not null);
    }

    public void RequestRecovery()
    {
        CancellationToken token;
        lock (_sync)
        {
            if (_disposed) return;
            token = _lifetime.Token;
        }
        if (Interlocked.Exchange(ref _recovering, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await RecoverAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _logger.LogDebug("Recuperación de la sala detenida al liberar el servicio.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fallo inesperado al recuperar la sala guardada.");
            }
            finally
            {
                Volatile.Write(ref _recovering, 0);
            }
        }, CancellationToken.None);
    }

    private void OnAccountChanged(object? sender, EventArgs e) => _ = HandleAccountChangedAsync();

    /// <summary>Con otra cuenta (o sin sesión) la participación de la anterior se finaliza: ya no se puede mandar el latido.</summary>
    private async Task HandleAccountChangedAsync()
    {
        try
        {
            if (!await EnsureLoadedAsync().ConfigureAwait(false)) return;
            RoomFinishSummary? finished = null;
            await _opLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                Tracked? tracked;
                lock (_sync)
                {
                    if (_disposed) return;
                    _code = null;
                    if (_state is { } state && _tracked?.RoomId != state.Id) _state = null;
                    tracked = _tracked;
                }
                if (tracked is not null && tracked.AccountId != _caller.CurrentAccountId)
                    finished = (await FinalizeLockedAsync(RoomFinishReason.AccountChanged, null).ConfigureAwait(false)).Summary;
            }
            finally
            {
                _opLock.Release();
            }
            await AnnounceAsync(finished).ConfigureAwait(false);
            RaiseStateChanged();
            // Vuelve la cuenta de una salida hecha sin red: se envía ya.
            if (_pendingLeave.Get() is { } pending && pending.AccountId == _caller.CurrentAccountId) RequestRecovery();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cerrar la sala tras cambiar la cuenta.");
        }
    }

    // ---------- SQLite y finalización ----------

    /// <summary>Lee la fila local la primera vez (o tras un fallo). false si SQLite falló.</summary>
    private async Task<bool> EnsureLoadedAsync()
    {
        lock (_sync) if (_loaded) return true;
        bool hasRoom;
        await _opLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            lock (_sync) if (_loaded) return true;
            Tracked? tracked;
            try
            {
                var row = await _db.GetActiveRoomSessionAsync().ConfigureAwait(false);
                tracked = row is null ? null : FromRow(row);
                if (row is not null && tracked is null)
                {
                    _logger.LogWarning("La sala guardada no se puede leer; se descarta.");
                    await _db.DeleteActiveRoomSessionAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo leer la sala guardada.");
                return false;
            }
            lock (_sync)
            {
                _tracked = tracked;
                _loaded = true;
                if (tracked is not null)
                {
                    _persistedContactUtc = tracked.LastServerUtc;
                    if (_state is null) _state = CachedState(tracked);
                }
            }
            hasRoom = tracked is not null;
            if (_gate.Set(hasRoom)) _session.NotifyRoomStateChanged();
        }
        finally
        {
            _opLock.Release();
        }
        if (hasRoom) RaiseStateChanged();
        return true;
    }

    /// <summary>Guarda la fila si hay cambios pendientes. Requiere <see cref="_opLock"/>. false si SQLite falló (se reintenta luego).</summary>
    private async Task<bool> PersistLockedAsync()
    {
        Tracked? tracked;
        lock (_sync)
        {
            if (!_dirty || _tracked is null) return true;
            tracked = _tracked;
        }
        try
        {
            await _db.SaveActiveRoomSessionAsync(ToRow(tracked)).ConfigureAwait(false);
            lock (_sync)
            {
                if (ReferenceEquals(_tracked, tracked)) _dirty = false;
                if (tracked.LastServerUtc > _persistedContactUtc) _persistedContactUtc = tracked.LastServerUtc;
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar la sala en curso; se reintentará.");
            return false;
        }
    }

    /// <summary>Toma <see cref="_opLock"/>, finaliza si la sala seguida es <paramref name="roomId"/>, y lanza los avisos.</summary>
    private async Task<RoomFinishSummary?> FinalizeAsync(RoomFinishReason reason, RoomEndReason? endReason, Guid roomId,
        DateTime? endAtUtc = null)
    {
        RoomFinishSummary? finished = null;
        await _opLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            bool matches;
            lock (_sync) matches = _tracked?.RoomId == roomId;
            if (matches) finished = (await FinalizeLockedAsync(reason, endReason, endAtUtc).ConfigureAwait(false)).Summary;
        }
        finally
        {
            _opLock.Release();
        }
        await AnnounceAsync(finished).ConfigureAwait(false);
        RaiseStateChanged();
        return finished;
    }

    /// <summary>
    /// Cierra la pertenencia (en el fin de la sala si terminó antes), calcula el estudio con <see cref="RoomPlan"/> y guarda la
    /// sesión con <see cref="DBManager.FinishActiveRoomSessionAsync"/>, que borra la fila. Idempotente: sin sala seguida no hace
    /// nada. Requiere <see cref="_opLock"/>. Si SQLite falla, la participación se conserva para reintentarlo.
    /// <para>
    /// Instante de cierre: ahora, o <paramref name="endAtUtc"/> si es anterior. Con <see cref="RoomFinishReason.NotAvailable"/>
    /// (expulsión, bloqueo o sala desaparecida), la última respuesta en la que se seguía dentro: no se sabe cuándo se salió y
    /// contar hasta ahora inflaría el estudio.
    /// </para>
    /// </summary>
    private async Task<(bool Ok, RoomFinishSummary? Summary)> FinalizeLockedAsync(RoomFinishReason reason, RoomEndReason? endReason,
        DateTime? endAtUtc = null)
    {
        Tracked? tracked;
        lock (_sync) tracked = _tracked;
        if (tracked is null) return (true, null);

        var limit = ServerNow();
        if (reason == RoomFinishReason.NotAvailable && tracked.LastServerUtc < limit) limit = tracked.LastServerUtc;
        if (endAtUtc is { } requested && requested < limit) limit = requested;
        var end = EffectiveEnd(tracked, limit);
        var membership = tracked.Membership.Select(m => m.EndUtc is null ? m with { EndUtc = end } : m).ToArray();
        var studied = tracked.Plan.GetStudiedTime(membership, tracked.Runs, end);
        var seconds = Math.Max(0, (int)Math.Floor(studied.TotalSeconds));
        var startedAt = tracked.Plan.GetFirstStudiedInstant(membership, tracked.Runs, end) ?? tracked.JoinedAtUtc;
        StudySession? saved;
        try
        {
            // Si el objetivo se borró mientras tanto, la sesión no se puede asociar a nada: solo se cierra la sala.
            var goalExists = seconds > 0 && await _db.GetGoalAsync(tracked.GoalId).ConfigureAwait(false) is not null;
            var session = new StudySession
            {
                GoalId = tracked.GoalId,
                StartedAtUtc = DateTime.SpecifyKind(startedAt, DateTimeKind.Utc),
                DurationSeconds = goalExists ? seconds : 0
            };
            await _db.FinishActiveRoomSessionAsync(session).ConfigureAwait(false);
            saved = session.DurationSeconds > 0 ? session : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar el estudio de la sala; se reintentará.");
            return (false, null);
        }

        var summary = new RoomFinishSummary(tracked.RoomId, tracked.GoalId, studied, saved, reason, endReason);
        lock (_sync)
        {
            _tracked = null;
            _dirty = false;
            _lastFinished = summary;
            if (_state?.Id == tracked.RoomId) _state = null;
            if (_code?.RoomId == tracked.RoomId) _code = null;
            _connectionLost = false;
        }
        if (_gate.Set(false)) _session.NotifyRoomStateChanged();
        _logger.LogInformation("Participación en sala cerrada ({Reason}, {Seconds} s de estudio).", reason, seconds);
        return (true, summary);
    }

    /// <summary>Los mismos avisos que al terminar una sesión local (logros, compartir y retos). Nunca lanza.</summary>
    private Task AnnounceAsync(RoomFinishSummary? finished) =>
        finished?.Session is { } session ? _session.AnnounceFinishedSessionAsync(session) : Task.CompletedTask;

    /// <summary>Fin de la pertenencia: ahora, o el fin de la sala si terminó antes.</summary>
    private static DateTime EffectiveEnd(Tracked tracked, DateTime serverNow) =>
        tracked.RoomEndedAtUtc is { } ended && ended < serverNow ? ended : serverNow;

    private ActiveRoomSession ToRow(Tracked tracked) => new()
    {
        RoomId = tracked.RoomId.ToString("D"),
        AccountId = tracked.AccountId.ToString("D"),
        GoalId = tracked.GoalId,
        JoinedAtUtc = tracked.JoinedAtUtc,
        MembershipJson = JsonSerializer.Serialize(tracked.Membership.ToArray(), ApiJsonContext.Default.RoomIntervalArray),
        RoomPlanJson = JsonSerializer.Serialize(tracked.Plan, ApiJsonContext.Default.RoomPlan),
        RunsJson = JsonSerializer.Serialize(tracked.Runs.ToArray(), ApiJsonContext.Default.RoomIntervalArray),
        RoomEndedAtUtc = tracked.RoomEndedAtUtc,
        // Hora del servidor de la última respuesta correcta (sin migración: la columna ya existía).
        UpdatedAtUtc = tracked.LastServerUtc
    };

    /// <summary>null si la fila no se puede interpretar.</summary>
    private Tracked? FromRow(ActiveRoomSession row)
    {
        if (!Guid.TryParse(row.RoomId, out var roomId) || roomId == Guid.Empty ||
            !Guid.TryParse(row.AccountId, out var accountId) || accountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(row.GoalId) || string.IsNullOrWhiteSpace(row.RoomPlanJson))
            return null;
        try
        {
            var plan = JsonSerializer.Deserialize(row.RoomPlanJson, ApiJsonContext.Default.RoomPlan);
            if (plan is not { StudyMinutes: > 0, Blocks: > 0, BreakMinutes: >= 0 }) return null;
            var joinedAt = SharingApiDates.AsUtc(row.JoinedAtUtc);
            var membership = ReadIntervals(row.MembershipJson);
            if (membership.Length == 0) membership = [new RoomInterval(joinedAt, null)];
            var lastServer = SharingApiDates.AsUtc(row.UpdatedAtUtc);
            if (lastServer < joinedAt) lastServer = joinedAt;
            return new Tracked(roomId, accountId, row.GoalId, joinedAt, membership, plan, ReadIntervals(row.RunsJson),
                row.RoomEndedAtUtc is { } ended ? SharingApiDates.AsUtc(ended) : null, lastServer);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "JSON no válido en la sala guardada.");
            return null;
        }
    }

    private static RoomInterval[] ReadIntervals(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? []
            : (JsonSerializer.Deserialize(json, ApiJsonContext.Default.RoomIntervalArray) ?? [])
                .Where(i => i is not null)
                .Select(i => new RoomInterval(SharingApiDates.AsUtc(i.StartUtc), i.EndUtc is { } e ? SharingApiDates.AsUtc(e) : null))
                .OrderBy(i => i.StartUtc)
                .ToArray();

    /// <summary>Estado aproximado a partir de la fila local, hasta la primera respuesta del servidor.</summary>
    private static RoomState CachedState(Tracked tracked)
    {
        var status = tracked.RoomEndedAtUtc is not null ? RoomStatus.Ended
            : tracked.Runs.Any(r => r.EndUtc is null) ? RoomStatus.Running
            : tracked.Runs.Count > 0 ? RoomStatus.Paused
            : RoomStatus.Lobby;
        DateTimeOffset? started = tracked.Runs.Count > 0 ? new DateTimeOffset(tracked.Runs[0].StartUtc) : null;
        DateTimeOffset? ended = tracked.RoomEndedAtUtc is { } e ? new DateTimeOffset(e) : null;
        return new RoomState(tracked.RoomId, status, null, tracked.Plan, new DateTimeOffset(tracked.JoinedAtUtc), started, ended,
            default, null, false, tracked.Runs, Array.Empty<RoomParticipant>())
        {
            GoalId = tracked.GoalId,
            IsFromCache = true
        };
    }

    // ---------- Conversión ----------

    /// <summary>null si el estado de la sala es desconocido para esta versión de la app.</summary>
    private static RoomState? ToState(RoomDto dto)
    {
        if (RoomApiValues.ParseStatus(dto.Status) is not { } status) return null;
        var runs = dto.Runs
            .Select(r => new RoomInterval(SharingApiDates.AsUtc(r.StartUtc), r.EndUtc is { } e ? SharingApiDates.AsUtc(e) : null))
            .OrderBy(r => r.StartUtc)
            .ToArray();
        var participants = dto.Participants
            .Select(p => new RoomParticipant(p.AccountId, p.DisplayName, p.IsOrganizer, p.IsMe,
                RoomApiValues.ParsePresence(p.Presence), Utc(p.JoinedAtUtc)))
            .ToArray();
        return new RoomState(dto.Id, status, RoomApiValues.ParseEndReason(dto.EndReason),
            new RoomPlan(dto.StudyMinutes, dto.BreakMinutes, dto.Blocks), Utc(dto.CreatedAtUtc),
            dto.StartedAtUtc is { } started ? Utc(started) : null, dto.EndedAtUtc is { } ended ? Utc(ended) : null,
            Utc(dto.CodeExpiresAtUtc), string.IsNullOrEmpty(dto.Code) ? null : dto.Code, dto.IsOrganizer, runs, participants);
    }

    /// <summary>
    /// Requiere <see cref="_sync"/>. Guarda el código si llega en claro; si no, añade el último conocido de esa sala mientras su
    /// caducidad no cambie (si cambió, se regeneró desde otro dispositivo).
    /// </summary>
    private RoomState RememberCodeLocked(RoomState state)
    {
        if (state.Code is { } code)
        {
            _code = new RememberedCode(state.Id, code, state.CodeExpiresAtUtc);
            return state;
        }
        if (state.IsEnded)
        {
            if (_code?.RoomId == state.Id) _code = null;
            return state;
        }
        return _code is { } known && known.RoomId == state.Id && known.ExpiresAtUtc == state.CodeExpiresAtUtc
            ? state with { Code = known.Code }
            : state;
    }

    private static DateTimeOffset Utc(DateTime value) => new(SharingApiDates.AsUtc(value));

    private DateTime UtcNow() => _time.GetUtcNow().UtcDateTime;

    private DateTime ServerNow()
    {
        TimeSpan offset;
        lock (_sync) offset = _offset;
        return UtcNow() + offset;
    }

    /// <summary>Desfase respecto al punto medio de la petición (la hora del servidor es de algún momento entre envío y respuesta).</summary>
    private static TimeSpan Offset(DateTime serverNow, DateTime before, DateTime after)
    {
        var roundTrip = after > before ? after - before : TimeSpan.Zero;
        return serverNow - (before + TimeSpan.FromTicks(roundTrip.Ticks / 2));
    }

    /// <summary>Requiere <see cref="_sync"/>.</summary>
    private bool IsCurrentAccountLocked(Guid accountId) => !_disposed && _caller.CurrentAccountId == accountId;

    private void RaiseStateChanged()
    {
        var handlers = StateChanged;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Un suscriptor de {Event} falló.", nameof(StateChanged));
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _caller.AccountChanged -= OnAccountChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    // ---------- Errores ----------

    private RoomsResult MapFailure<T>(AuthenticatedCallResult<T> call, string operation)
    {
        if (call.ApiError is { } error) return FromApiError(error, operation);
        if (call.IsAccountMismatch) return RoomsResult.Failure(RoomsResultStatus.AccountChanged);
        var status = call.SessionFailure switch
        {
            AccountResultStatus.NotSignedIn => RoomsResultStatus.NotSignedIn,
            AccountResultStatus.SessionExpired => RoomsResultStatus.SessionExpired,
            AccountResultStatus.StorageFailed => RoomsResultStatus.StorageFailed,
            AccountResultStatus.NoNetwork => RoomsResultStatus.NoNetwork,
            AccountResultStatus.ServerNotConfigured => RoomsResultStatus.ServerNotConfigured,
            AccountResultStatus.TooManyRequests => RoomsResultStatus.TooManyRequests,
            _ => RoomsResultStatus.ServerUnavailable
        };
        _logger.LogInformation("Operación de salas sin sesión utilizable ({Operation}): {Session} → {Result}.",
            operation, call.SessionFailure, status);
        return RoomsResult.Failure(status);
    }

    private RoomsResult FromApiError(ApiException ex, string operation)
    {
        var result = ex.Kind switch
        {
            ApiErrorKind.NoNetwork => RoomsResult.Failure(RoomsResultStatus.NoNetwork),
            ApiErrorKind.ServerNotConfigured => RoomsResult.Failure(RoomsResultStatus.ServerNotConfigured),
            ApiErrorKind.TooManyRequests => new RoomsResult { Status = RoomsResultStatus.TooManyRequests, RetryAfter = ex.RetryAfter },
            _ when ex.Is(ApiErrorKind.Forbidden, ApiErrorCodes.NotFriends) || ex.Is(ApiErrorKind.Validation, ApiErrorCodes.NotFriends)
                => RoomsResult.Failure(RoomsResultStatus.NotFriends),
            ApiErrorKind.Validation => new RoomsResult
            {
                Status = RoomsResultStatus.ValidationFailed, FieldErrors = NormalizeFieldErrors(ex.FieldErrors)
            },
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.NotFound) => RoomsResult.Failure(RoomsResultStatus.NotFound),
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.InvalidCode) => RoomsResult.Failure(RoomsResultStatus.InvalidCode),
            _ when ex.Is(ApiErrorKind.Forbidden, ApiErrorCodes.Forbidden) => RoomsResult.Failure(RoomsResultStatus.Forbidden),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.RoomFull) => RoomsResult.Failure(RoomsResultStatus.RoomFull),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.RoomLimit) => RoomsResult.Failure(RoomsResultStatus.RoomLimit),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.Removed) => RoomsResult.Failure(RoomsResultStatus.Removed),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.AccountBlocked) => RoomsResult.Failure(RoomsResultStatus.AccountBlocked),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.BlockedByAccount) => RoomsResult.Failure(RoomsResultStatus.BlockedByAccount),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.InvalidState) => RoomsResult.Failure(RoomsResultStatus.InvalidState),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.NotEnoughParticipants) => RoomsResult.Failure(RoomsResultStatus.NotEnoughParticipants),
            // 401/403/404 sin un code conocido (plataforma, proxy o servidor sin el endpoint), 5xx, tiempo agotado...
            _ => RoomsResult.Failure(RoomsResultStatus.ServerUnavailable)
        };
        _logger.LogInformation("Operación de salas fallida ({Operation}): {Kind} ({Status}, code {Code}) → {Result}.",
            operation, ex.Kind, ex.StatusCode, ex.Code, result.Status);
        return result;
    }

    /// <summary>Lleva las claves del servidor («StudyMinutes», «$.blocks», «request.Code»…) a <see cref="RoomFields"/>.</summary>
    private static Dictionary<string, IReadOnlyList<string>> NormalizeFieldErrors(IReadOnlyDictionary<string, string[]> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, messages) in errors)
        {
            var name = key[(key.LastIndexOf('.') + 1)..];
            var field = FieldAliases.GetValueOrDefault(name)
                ?? KnownFields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)) ?? key;
            result[field] = result.TryGetValue(field, out var existing) ? (string[])[.. existing, .. messages] : messages;
        }
        return result;
    }

    private static RoomsResult Invalid(IReadOnlyDictionary<string, IReadOnlyList<string>> errors) =>
        new() { Status = RoomsResultStatus.ValidationFailed, FieldErrors = errors };

    private RoomsResult<RoomState> UnknownValues(string operation)
    {
        _logger.LogWarning("Sala con un estado desconocido para esta versión de la app ({Operation}).", operation);
        return RoomsResult<RoomState>.From(RoomsResult.Failure(RoomsResultStatus.ServerUnavailable));
    }

    private static void ThrowIfEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador no puede estar vacío.", paramName);
    }
}
