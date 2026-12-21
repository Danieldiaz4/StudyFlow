using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Singleton a propósito: conserva en memoria la lista y el detalle de los retos de la cuenta, lo ya enviado en esta
/// ejecución y una única sincronización de contribuciones. Nada de esto se guarda en SQLite, Preferences ni
/// SecureStorage; solo el identificador aleatorio del dispositivo va en <see cref="IDeviceIdStore"/> (fuera de las copias
/// de seguridad).
/// <para>
/// Aislamiento entre cuentas: la caché va ligada a <see cref="_cacheAccountId"/>. <see cref="IAuthenticatedApiCaller.AccountChanged"/>
/// la vacía, y antes de aplicar cualquier respuesta se comprueba bajo <see cref="_sync"/> que la cuenta con la que se hizo
/// la llamada sigue siendo la vigente; si no, se descarta (<see cref="ChallengesResultStatus.AccountChanged"/>).
/// </para>
/// <para>
/// Concurrencia: <see cref="_sync"/> solo protege operaciones en memoria cortas, nunca una petición HTTP ni SQLite. Cada
/// cambio confirmado incrementa <see cref="_listVersion"/> y <see cref="_detailVersion"/>: una consulta que empezó antes
/// no sobrescribe la caché con datos anteriores a ese cambio (la lista se vuelve a pedir una vez).
/// </para>
/// </summary>
public sealed class ChallengesService : IChallengesService, IChallengeSignals, IDisposable
{
    /// <summary>
    /// Antigüedad máxima de la lista en caché para decidir a qué retos enviar contribuciones sin volver a pedirla. Solo
    /// afecta a la sincronización: «Retos» pide siempre la lista al servidor al abrirse.
    /// </summary>
    internal static readonly TimeSpan SyncListMaxAge = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Vida máxima de la huella de un conjunto confirmado: pasado este tiempo se vuelve a enviar aunque no haya cambiado.
    /// El servidor ignora una sesión que ya llegó desde otro dispositivo; si ese dispositivo deja de incluirla después, solo
    /// un reenvío de este la vuelve a contar. El PUT es idempotente, así que el coste es un envío por reto y disparador.
    /// </summary>
    internal static readonly TimeSpan SentSetMaxAge = SyncListMaxAge;

    /// <summary>Margen hacia atrás al buscar sesiones que empiezan antes del inicio del reto (contrato).</summary>
    private static readonly TimeSpan SessionLookback = TimeSpan.FromHours(24);

    private static readonly string[] KnownFields =
    [
        ChallengeFields.Title, ChallengeFields.StartDate, ChallengeFields.GoalMinutes, ChallengeFields.InviteeIds,
        ChallengeFields.AccountIds, ChallengeFields.TimeZoneId
    ];

    private readonly Conexion _api;
    private readonly IAuthenticatedApiCaller _caller;
    private readonly DBManager _db;
    private readonly IDeviceIdStore _deviceIdStore;
    private readonly TimeProvider _time;
    private readonly ILogger<ChallengesService> _logger;
    private readonly CancellationTokenSource _lifetime = new();

    private readonly Lock _sync = new();
    // Estado protegido por _sync. Invariante: si hay datos en caché, _cacheAccountId no es null.
    private Guid? _cacheAccountId;
    private Dictionary<Guid, ChallengeSummary>? _items;
    private DateTimeOffset _itemsRetrievedAtUtc;
    private long _listVersion;
    private readonly Dictionary<Guid, ChallengeDetail> _details = [];
    private long _detailVersion;
    // Último conjunto de sesiones enviado por reto (ver SentSet) y retos cuya ventana de envío está cerrada.
    private readonly Dictionary<Guid, SentSet> _sentSets = [];
    private readonly HashSet<Guid> _submissionClosed = [];
    private bool _disposed;

    // Sincronización única (protegida por _syncGate): mientras corre una, las peticiones se agrupan en la siguiente.
    private readonly Lock _syncGate = new();
    private bool _syncRunning;
    private TaskCompletionSource<ChallengesResult>? _nextSync;

    private readonly Lock _deviceLock = new();
    private Guid? _deviceId;

    public ChallengesService(Conexion api, IAuthenticatedApiCaller caller, DBManager db, IDeviceIdStore deviceIdStore,
        TimeProvider time, ILogger<ChallengesService> logger)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(deviceIdStore);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _caller = caller;
        _db = db;
        _deviceIdStore = deviceIdStore;
        _time = time;
        _logger = logger;
        _caller.AccountChanged += OnAccountChanged;
    }

    public event EventHandler? ContributionsSynced;

    // ---------- Consultas ----------

    public async Task<ChallengesResult<ChallengesOverview>> GetChallengesAsync(bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && GetCachedOverview() is { } cached) return ChallengesResult<ChallengesOverview>.Ok(cached);
        var fetch = await FetchListAsync(cancellationToken).ConfigureAwait(false);
        return fetch.Failure is { } failure
            ? ChallengesResult<ChallengesOverview>.From(failure, failure.Status == ChallengesResultStatus.AccountChanged ? null : GetCachedOverview())
            : ChallengesResult<ChallengesOverview>.Ok(ChallengesOverview.From(fetch.Items, fetch.RetrievedAtUtc));
    }

    public ChallengesOverview? GetCachedChallenges() => GetCachedOverview();

    public ChallengeDetail? GetCachedChallenge(Guid challengeId) => GetCachedDetail(challengeId);

    public async Task<ChallengesResult<ChallengeDetail>> GetChallengeAsync(Guid challengeId, bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        if (!forceRefresh && GetCachedDetail(challengeId) is { } cached) return ChallengesResult<ChallengeDetail>.Ok(cached);

        long version;
        lock (_sync) version = _detailVersion;
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.GetChallengeAsync(token, challengeId, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess)
        {
            var failure = ForgetIfNotFound(MapFailure(call, "detalle de reto"), call.AccountId, challengeId);
            var lastKnown = failure.Status is ChallengesResultStatus.NotFound or ChallengesResultStatus.AccountChanged
                ? null
                : GetCachedDetail(challengeId);
            return ChallengesResult<ChallengeDetail>.From(failure, lastKnown);
        }

        if (ToDetail(call.Value!) is not { } detail) return UnknownValues<ChallengeDetail>("detalle de reto");
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<ChallengeDetail>();
            // Si entretanto se confirmó un cambio, la caché ya tiene un estado igual o más reciente que esta respuesta.
            if (_detailVersion == version)
            {
                ForgetSentSetIfMySecondsDroppedLocked(detail.Summary);
                _details[challengeId] = detail;
                if (_items is not null) _items[challengeId] = detail.Summary;
            }
        }
        return ChallengesResult<ChallengeDetail>.Ok(detail);
    }

    public ChallengeStartDateRange GetStartDateRange() => ChallengeRules.GetStartDateRange(Today());

    // ---------- Acciones ----------

    public async Task<ChallengesResult<ChallengeDetail>> CreateChallengeAsync(string title, DateOnly startDate, int goalMinutes,
        IReadOnlyCollection<Guid> inviteeIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inviteeIds);
        var normalizedTitle = ChallengeRules.NormalizeTitle(title);
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        AddError(errors, ChallengeFields.Title, ChallengeRules.ValidateTitle(normalizedTitle));
        AddError(errors, ChallengeFields.StartDate, ChallengeRules.ValidateStartDate(startDate, Today()));
        AddError(errors, ChallengeFields.GoalMinutes, ChallengeRules.ValidateGoalMinutes(goalMinutes));
        AddError(errors, ChallengeFields.InviteeIds, ChallengeRules.ValidateInvitees(inviteeIds));
        if (errors.Count > 0)
            return ChallengesResult<ChallengeDetail>.From(new ChallengesResult { Status = ChallengesResultStatus.ValidationFailed, FieldErrors = errors });

        if (ChallengeTimeZones.ToIanaId(_time.LocalTimeZone) is not { } timeZoneId)
        {
            _logger.LogWarning("La zona horaria del dispositivo no tiene id IANA; no se puede crear el reto.");
            return ChallengesResult<ChallengeDetail>.From(ChallengesResult.Failure(ChallengesResultStatus.InvalidTimeZone));
        }

        var request = new CreateChallengeRequest(normalizedTitle, startDate, timeZoneId, goalMinutes, inviteeIds.Distinct().ToArray());
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.CreateChallengeAsync(token, request, ct), cancellationToken).ConfigureAwait(false);
        return ApplyConfirmed(call, "crear reto", null);
    }

    public async Task<ChallengesResult<ChallengeDetail>> InviteAsync(Guid challengeId, IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        ArgumentNullException.ThrowIfNull(accountIds);
        if (ChallengeRules.ValidateNewInvitations(accountIds) is { } message)
            return ChallengesResult<ChallengeDetail>.From(Invalid(ChallengeFields.AccountIds, message));

        var request = new InviteToChallengeRequest(accountIds.Distinct().ToArray());
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.InviteToChallengeAsync(token, challengeId, request, ct), cancellationToken).ConfigureAwait(false);
        return ApplyConfirmed(call, "invitar al reto", challengeId);
    }

    public async Task<ChallengesResult<ChallengeDetail>> RevokeInvitationAsync(Guid challengeId, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        ThrowIfEmpty(accountId, nameof(accountId));
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.RevokeChallengeInvitationAsync(token, challengeId, accountId, ct), cancellationToken).ConfigureAwait(false);
        return ApplyConfirmed(call, "retirar invitación al reto", challengeId);
    }

    public async Task<ChallengesResult<ChallengeDetail>> AcceptAsync(Guid challengeId, int goalMinutes,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        if (ChallengeRules.ValidateGoalMinutes(goalMinutes) is { } message)
            return ChallengesResult<ChallengeDetail>.From(Invalid(ChallengeFields.GoalMinutes, message));

        var request = new ChallengeGoalRequest(goalMinutes);
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.AcceptChallengeAsync(token, challengeId, request, ct), cancellationToken).ConfigureAwait(false);
        return ApplyConfirmed(call, "aceptar reto", challengeId);
    }

    public async Task<ChallengesResult> DeclineAsync(Guid challengeId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        var call = await _caller.CallAuthenticatedAsync(async (token, ct) =>
        {
            await _api.DeclineChallengeAsync(token, challengeId, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return ForgetIfNotFound(MapFailure(call, "rechazar reto"), call.AccountId, challengeId);
        return TryForget(call.AccountId, challengeId)
            ? ChallengesResult.Ok()
            : ChallengesResult.Failure(ChallengesResultStatus.AccountChanged);
    }

    public async Task<ChallengesResult<ChallengeDetail>> UpdateGoalAsync(Guid challengeId, int goalMinutes,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        if (ChallengeRules.ValidateGoalMinutes(goalMinutes) is { } message)
            return ChallengesResult<ChallengeDetail>.From(Invalid(ChallengeFields.GoalMinutes, message));

        var request = new ChallengeGoalRequest(goalMinutes);
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.UpdateChallengeGoalAsync(token, challengeId, request, ct), cancellationToken).ConfigureAwait(false);
        return ApplyConfirmed(call, "cambiar meta del reto", challengeId);
    }

    public async Task<ChallengesResult<ChallengeDetail>> LeaveAsync(Guid challengeId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(challengeId, nameof(challengeId));
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.LeaveChallengeAsync(token, challengeId, ct), cancellationToken).ConfigureAwait(false);
        // Un invitado que sale antes del inicio deja de ver el reto: el 200 trae un DTO mínimo que no se cachea.
        if (call.IsSuccess && ToDetail(call.Value!) is { Summary.IsGuestLeftBeforeStart: true } left)
            return TryForget(call.AccountId, challengeId)
                ? ChallengesResult<ChallengeDetail>.Ok(left)
                : AccountChanged<ChallengeDetail>();
        return ApplyConfirmed(call, "abandonar reto", challengeId);
    }

    /// <summary>Guarda en caché el reto devuelto por una acción confirmada (si la cuenta sigue siendo la vigente).</summary>
    /// <param name="challengeId">Reto afectado (para quitarlo de la caché con un 404); null al crear.</param>
    private ChallengesResult<ChallengeDetail> ApplyConfirmed(AuthenticatedCallResult<ChallengeDto> call, string operation, Guid? challengeId)
    {
        if (!call.IsSuccess)
        {
            var failure = MapFailure(call, operation);
            if (challengeId is { } id) failure = ForgetIfNotFound(failure, call.AccountId, id);
            return ChallengesResult<ChallengeDetail>.From(failure);
        }

        if (ToDetail(call.Value!) is not { } detail) return UnknownValues<ChallengeDetail>(operation);
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<ChallengeDetail>();
            _listVersion++;
            _detailVersion++;
            _details[detail.Id] = detail;
            if (_items is not null) _items[detail.Id] = detail.Summary;
        }
        return ChallengesResult<ChallengeDetail>.Ok(detail);
    }

    // ---------- Sincronización de contribuciones ----------

    public Task<ChallengesResult> SyncContributionsAsync(CancellationToken cancellationToken = default) =>
        StartSync().WaitAsync(cancellationToken);

    public void RequestContributionSync() => _ = StartSync();

    /// <summary>
    /// Pide una pasada y arranca el bucle si no corre. Todas las peticiones que llegan mientras corre una pasada comparten
    /// la siguiente. La tarea devuelta nunca falla.
    /// </summary>
    private Task<ChallengesResult> StartSync()
    {
        lock (_syncGate)
        {
            if (_disposed) return Task.FromResult(ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable));
            _nextSync ??= new TaskCompletionSource<ChallengesResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = _nextSync.Task;
            if (!_syncRunning)
            {
                _syncRunning = true;
                _ = Task.Run(SyncLoopAsync);
            }
            return pending;
        }
    }

    private async Task SyncLoopAsync()
    {
        while (true)
        {
            TaskCompletionSource<ChallengesResult> current;
            CancellationToken token;
            lock (_syncGate)
            {
                if (_nextSync is null || _disposed)
                {
                    _syncRunning = false;
                    _nextSync?.TrySetResult(ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable));
                    _nextSync = null;
                    return;
                }
                current = _nextSync;
                _nextSync = null;
                token = _lifetime.Token;
            }

            ChallengesResult result;
            try
            {
                result = await SyncOnceAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _logger.LogDebug("Sincronización de contribuciones detenida al liberar el servicio.");
                result = ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable);
            }
            catch (Exception ex)
            {
                // Fallo local (SQLite, preferencias...): el próximo disparador lo vuelve a intentar.
                _logger.LogError(ex, "Fallo inesperado al sincronizar las contribuciones a retos.");
                result = ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable);
            }
            current.TrySetResult(result);
        }
    }

    private async Task<ChallengesResult> SyncOnceAsync(CancellationToken cancellationToken)
    {
        if (!_api.IsConfigured) return ChallengesResult.Failure(ChallengesResultStatus.ServerNotConfigured);

        var list = await GetListForSyncAsync(cancellationToken).ConfigureAwait(false);
        if (list.Failure is { } listFailure) return listFailure;

        var now = _time.GetUtcNow();
        Guid[] closed;
        lock (_sync) closed = _cacheAccountId == list.AccountId ? [.. _submissionClosed] : [];
        var eligible = list.Items.Where(c => IsAcceptingContributions(c, now) && !closed.Contains(c.Id)).ToArray();
        if (eligible.Length == 0) return ChallengesResult.Ok();

        var deviceId = GetDeviceId();
        var changed = false;
        foreach (var challenge in eligible)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessions = await BuildContributionAsync(challenge, now).ConfigureAwait(false);
            var fingerprint = Fingerprint(sessions);
            lock (_sync)
            {
                if (_cacheAccountId == list.AccountId && _sentSets.TryGetValue(challenge.Id, out var sent) &&
                    sent.Covers(fingerprint, now))
                    continue;
            }

            var request = new PutContributionsRequest(sessions);
            var call = await _caller.CallAuthenticatedAsync(list.AccountId,
                (token, ct) => _api.PutChallengeContributionsAsync(token, challenge.Id, deviceId, request, ct),
                cancellationToken).ConfigureAwait(false);
            if (!call.IsSuccess)
            {
                var failure = MapFailure(call, "contribuciones a reto");
                if (!HandleContributionFailure(failure, list.AccountId, challenge.Id, fingerprint)) return failure;
                continue;
            }

            switch (ApplyCountedSeconds(list.AccountId, challenge.Id, new SentSet(fingerprint, _time.GetUtcNow() + SentSetMaxAge),
                        call.Value!.CountedSeconds!.Value))
            {
                case null: return ChallengesResult.Failure(ChallengesResultStatus.AccountChanged);
                case true: changed = true; break;
            }
        }

        if (changed) RaiseContributionsSynced();
        return ChallengesResult.Ok();
    }

    /// <summary>Activo en el reto, reto no consolidado ni cancelado, y ahora entre el inicio y el cierre de envíos.</summary>
    private static bool IsAcceptingContributions(ChallengeSummary challenge, DateTimeOffset now) =>
        challenge.MyState == ChallengeParticipantState.Active && !challenge.IsFinished &&
        now >= challenge.StartUtc && now < challenge.SubmissionClosesUtc;

    /// <summary>
    /// true si la pasada puede seguir con el siguiente reto. <c>submission_closed</c> no se reintenta; un 404 quita el reto;
    /// <c>challenge_not_started</c> (reloj adelantado) se reintenta en otra pasada; un 400 no se repite con el mismo conjunto.
    /// Los fallos de red, sesión o servidor detienen la pasada.
    /// </summary>
    private bool HandleContributionFailure(ChallengesResult failure, Guid accountId, Guid challengeId, string fingerprint)
    {
        switch (failure.Status)
        {
            case ChallengesResultStatus.SubmissionClosed:
            case ChallengesResultStatus.ChallengeEnded:
                lock (_sync)
                {
                    if (!EnsureCurrentAccountLocked(accountId)) return false;
                    _submissionClosed.Add(challengeId);
                }
                _logger.LogInformation("Ventana de envío cerrada en un reto; no se reintenta.");
                return true;
            case ChallengesResultStatus.NotFound:
                return TryForget(accountId, challengeId);
            case ChallengesResultStatus.ChallengeNotStarted:
                return true;
            case ChallengesResultStatus.ValidationFailed:
                lock (_sync)
                {
                    if (!EnsureCurrentAccountLocked(accountId)) return false;
                    // Sin caducidad: el servidor rechazaría de nuevo el mismo conjunto. Se reenvía cuando cambie.
                    _sentSets[challengeId] = new SentSet(fingerprint, null);
                }
                _logger.LogWarning("El servidor rechazó el conjunto de sesiones de un reto; no se reenvía sin cambios.");
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Anota el conjunto confirmado y los segundos contados en la caché. null si la cuenta cambió; true si cambiaron los
    /// minutos propios de algún reto en caché.
    /// </summary>
    private bool? ApplyCountedSeconds(Guid accountId, Guid challengeId, SentSet sent, int countedSeconds)
    {
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(accountId)) return null;
            _sentSets[challengeId] = sent;
            var changed = false;
            if (_items is not null && _items.TryGetValue(challengeId, out var summary) && summary.MySeconds != countedSeconds)
            {
                _items[challengeId] = WithMySeconds(summary, countedSeconds);
                changed = true;
            }
            if (_details.TryGetValue(challengeId, out var detail) && detail.Summary.MySeconds != countedSeconds)
            {
                _details[challengeId] = detail with
                {
                    Summary = WithMySeconds(detail.Summary, countedSeconds),
                    Participants = detail.Participants
                        .Select(p => p.IsMe
                            ? p with { CountedSeconds = countedSeconds, Met = p.GoalMinutes is { } goal && countedSeconds >= goal * 60 }
                            : p)
                        .ToArray()
                };
                changed = true;
            }
            return changed;
        }
    }

    /// <summary>Resumen con los segundos propios nuevos; ajusta <see cref="ChallengeSummary.MetCount"/> si cambia el cumplimiento propio.</summary>
    private static ChallengeSummary WithMySeconds(ChallengeSummary summary, int seconds)
    {
        var updated = summary with { MySeconds = seconds };
        var delta = (updated.HasMetMyGoal ? 1 : 0) - (summary.HasMetMyGoal ? 1 : 0);
        return delta == 0 ? updated : updated with { MetCount = Math.Clamp(summary.MetCount + delta, 0, Math.Max(summary.ActiveCount, 0)) };
    }

    /// <summary>Lista para decidir a qué retos enviar: la caché de la cuenta vigente si es reciente; si no, el servidor.</summary>
    private async Task<ListFetch> GetListForSyncAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (CacheBelongsToCurrentAccountLocked() && _items is not null &&
                _time.GetUtcNow() - _itemsRetrievedAtUtc < SyncListMaxAge)
                return new ListFetch(null, _cacheAccountId!.Value, _items.Values.ToArray(), _itemsRetrievedAtUtc);
        }
        return await FetchListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sesiones locales que tocan el periodo [inicio, fin) del reto, con duración entre 1 s y 24 h (recortada) y sin
    /// empezar más de 5 min en el futuro. Como máximo 500: si hubiera más, las que más tiempo aportan al periodo.
    /// </summary>
    private async Task<ContributionSessionDto[]> BuildContributionAsync(ChallengeSummary challenge, DateTimeOffset now)
    {
        var start = challenge.StartUtc.UtcDateTime;
        var end = challenge.EndUtc.UtcDateTime;
        var latestStart = (now + ChallengeRules.ContributionFutureTolerance).UtcDateTime;
        var rows = await _db.GetSessionsOverlappingAsync(start, end, SessionLookback).ConfigureAwait(false);
        return rows
            .Select(r => new ContributionSessionDto(
                SessionGuid(r.Id),
                DateTime.SpecifyKind(r.StartedAtUtc, DateTimeKind.Utc),
                Math.Min(r.DurationSeconds, ChallengeRules.MaxContributionSessionSeconds)))
            .Where(s => s.DurationSeconds > 0 && s.StartedAtUtc <= latestStart && Overlap(s, start, end) > TimeSpan.Zero)
            .DistinctBy(s => s.SessionId)
            .OrderByDescending(s => Overlap(s, start, end))
            .ThenBy(s => s.SessionId)
            .Take(ChallengeRules.MaxContributionSessions)
            .OrderBy(s => s.StartedAtUtc)
            .ThenBy(s => s.SessionId)
            .ToArray();
    }

    private static TimeSpan Overlap(ContributionSessionDto session, DateTime start, DateTime end)
    {
        var sessionEnd = session.StartedAtUtc.AddSeconds(session.DurationSeconds);
        var from = session.StartedAtUtc > start ? session.StartedAtUtc : start;
        var to = sessionEnd < end ? sessionEnd : end;
        return to > from ? to - from : TimeSpan.Zero;
    }

    /// <summary>El id local si es un GUID; si no (datos antiguos), uno determinista derivado de él.</summary>
    private static Guid SessionGuid(string id) =>
        Guid.TryParse(id, out var guid) && guid != Guid.Empty ? guid : SocialPostId.FromKey("study-session|" + id);

    private static string Fingerprint(IReadOnlyList<ContributionSessionDto> sessions)
    {
        var builder = new StringBuilder(sessions.Count * 48);
        foreach (var s in sessions)
        {
            builder.Append(s.SessionId.ToString("N")).Append('|')
                .Append(s.StartedAtUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(s.DurationSeconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>
    /// GUID aleatorio del dispositivo en <see cref="IDeviceIdStore"/>; si falta o no es válido se genera otro (inocuo: el
    /// servidor deduplica por sesión). Si no se puede leer o guardar, uno solo para esta ejecución.
    /// </summary>
    private Guid GetDeviceId()
    {
        lock (_deviceLock)
        {
            if (_deviceId is { } known) return known;
            Guid id;
            try
            {
                if (!Guid.TryParse(_deviceIdStore.Read(), out id) || id == Guid.Empty)
                {
                    id = Guid.NewGuid();
                    _deviceIdStore.Write(id.ToString("D"));
                }
            }
            catch (Exception ex)
            {
                id = Guid.NewGuid();
                _logger.LogWarning(ex, "No se pudo leer o guardar el identificador del dispositivo; se usa uno temporal.");
            }
            _deviceId = id;
            return id;
        }
    }

    private void RaiseContributionsSynced()
    {
        var handlers = ContributionsSynced;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Un suscriptor de {Event} falló.", nameof(ContributionsSynced));
            }
        }
    }

    // ---------- Lista y caché ----------

    /// <summary>Resultado de pedir la lista: <see cref="Failure"/> o la cuenta, los retos y el momento de la consulta.</summary>
    private sealed record ListFetch(ChallengesResult? Failure, Guid AccountId, IReadOnlyList<ChallengeSummary> Items,
        DateTimeOffset RetrievedAtUtc);

    /// <summary>
    /// Huella del último conjunto enviado a un reto. <see cref="ExpiresAtUtc"/> es null si el servidor lo rechazó (no se
    /// reenvía hasta que cambie); si lo confirmó, se reenvía igual pasado <see cref="SentSetMaxAge"/>.
    /// </summary>
    private readonly record struct SentSet(string Fingerprint, DateTimeOffset? ExpiresAtUtc)
    {
        public bool Covers(string fingerprint, DateTimeOffset now) =>
            string.Equals(Fingerprint, fingerprint, StringComparison.Ordinal) && (ExpiresAtUtc is not { } expires || now < expires);
    }

    private async Task<ListFetch> FetchListAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            long version;
            lock (_sync) version = _listVersion;

            var call = await _caller.CallAuthenticatedAsync(
                (token, ct) => _api.GetChallengesAsync(token, ct), cancellationToken).ConfigureAwait(false);
            if (!call.IsSuccess) return new ListFetch(MapFailure(call, "lista de retos"), Guid.Empty, Array.Empty<ChallengeSummary>(), default);

            var items = ToSummaries(call.Value!.Items);
            var now = _time.GetUtcNow();
            lock (_sync)
            {
                if (!EnsureCurrentAccountLocked(call.AccountId))
                    return new ListFetch(ChallengesResult.Failure(ChallengesResultStatus.AccountChanged), Guid.Empty, Array.Empty<ChallengeSummary>(), default);
                if (_listVersion == version)
                {
                    foreach (var item in items) ForgetSentSetIfMySecondsDroppedLocked(item);
                    _items = items.ToDictionary(c => c.Id);
                    _itemsRetrievedAtUtc = now;
                    // Un reto que ya no aparece no puede seguir recibiendo contribuciones.
                    _submissionClosed.IntersectWith(_items.Keys);
                    return new ListFetch(null, call.AccountId!.Value, items, now);
                }
            }
            // Un cambio confirmado llegó durante la consulta: puede que la respuesta no lo refleje.
            if (attempt > 0) return new ListFetch(null, call.AccountId!.Value, items, now);
            _logger.LogDebug("Los retos cambiaron durante la consulta; se vuelve a pedir la lista.");
        }
    }

    private ChallengeSummary[] ToSummaries(IReadOnlyList<ChallengeSummaryDto> items)
    {
        var result = new List<ChallengeSummary>(items.Count);
        foreach (var dto in items)
        {
            if (ToSummary(dto) is { } summary) result.Add(summary);
            else _logger.LogInformation("Se omite un reto con un estado desconocido ({Status}/{State}).", dto.Status, dto.MyState);
        }
        return result.DistinctBy(c => c.Id).ToArray();
    }

    /// <summary>null si el estado del reto o el propio son desconocidos para esta versión de la app.</summary>
    private static ChallengeSummary? ToSummary(ChallengeSummaryDto dto)
    {
        if (ChallengeApiValues.ParseStatus(dto.Status) is not { } status ||
            ChallengeApiValues.ParseParticipantState(dto.MyState) is not { } myState)
            return null;
        return new ChallengeSummary(dto.Id, dto.Title, status, Utc(dto.StartUtc), Utc(dto.EndUtc), Utc(dto.SubmissionClosesUtc),
            dto.TimeZoneId, myState, dto.MyGoalMinutes, dto.MySeconds, dto.ActiveCount, dto.MetCount, dto.IsOrganizer,
            dto.OrganizerName ?? string.Empty, dto.EarnedBadge);
    }

    /// <summary>null si el reto tiene un estado desconocido. Los participantes con un estado desconocido se omiten.</summary>
    private static ChallengeDetail? ToDetail(ChallengeDto dto)
    {
        if (ToSummary(dto.ToSummaryDto()) is not { } summary) return null;
        var participants = dto.Participants
            .Select(p => ChallengeApiValues.ParseParticipantState(p.State) is { } state
                ? new ChallengeParticipant(p.AccountId, p.DisplayName, state, p.GoalMinutes, p.CountedSeconds, p.Met, p.IsOrganizer, p.IsMe)
                : null)
            .OfType<ChallengeParticipant>()
            .ToArray();
        return new ChallengeDetail(summary, dto.StartDate, ChallengeApiValues.ParseCancelReason(dto.CancelReason),
            dto.IsProvisional, participants);
    }

    private static DateTimeOffset Utc(DateTime value) => new(SharingApiDates.AsUtc(value));

    private DateOnly Today() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    private ChallengesOverview? GetCachedOverview()
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked() || _items is null) return null;
            return ChallengesOverview.From(_items.Values, _itemsRetrievedAtUtc) with { IsFromCache = true };
        }
    }

    private ChallengeDetail? GetCachedDetail(Guid challengeId)
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked()) return null;
            return _details.TryGetValue(challengeId, out var detail) ? detail with { IsFromCache = true } : null;
        }
    }

    /// <summary>Quita el reto de la caché (rechazado o 404). false si la cuenta ya no es la vigente (no se toca nada).</summary>
    private bool TryForget(Guid? accountId, Guid challengeId)
    {
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(accountId)) return false;
            _listVersion++;
            _detailVersion++;
            _items?.Remove(challengeId);
            _details.Remove(challengeId);
            _sentSets.Remove(challengeId);
            _submissionClosed.Remove(challengeId);
            return true;
        }
    }

    /// <summary>
    /// Requiere <see cref="_sync"/>. Si el servidor cuenta ahora menos segundos propios que los que había en caché (p. ej.
    /// otro dispositivo dejó de enviar una sesión que el servidor había ignorado desde este), olvida el conjunto confirmado
    /// para reenviarlo en la próxima sincronización sin esperar a <see cref="SentSetMaxAge"/>. Los conjuntos rechazados se
    /// conservan: reenviarlos sin cambios fallaría igual.
    /// </summary>
    private void ForgetSentSetIfMySecondsDroppedLocked(ChallengeSummary updated)
    {
        if (!_sentSets.TryGetValue(updated.Id, out var sent) || sent.ExpiresAtUtc is null) return;
        int? previous = _items is not null && _items.TryGetValue(updated.Id, out var cached) ? cached.MySeconds
            : _details.TryGetValue(updated.Id, out var detail) ? detail.Summary.MySeconds
            : null;
        if (previous is { } seconds && updated.MySeconds < seconds) _sentSets.Remove(updated.Id);
    }

    private ChallengesResult ForgetIfNotFound(ChallengesResult failure, Guid? accountId, Guid challengeId)
    {
        if (failure.Status != ChallengesResultStatus.NotFound) return failure;
        return TryForget(accountId, challengeId) ? failure : ChallengesResult.Failure(ChallengesResultStatus.AccountChanged);
    }

    /// <summary>
    /// Requiere <see cref="_sync"/>. true si <paramref name="accountId"/> es la cuenta vigente; entonces la caché queda
    /// ligada a ella (si era de otra cuenta, se vacía antes).
    /// </summary>
    private bool EnsureCurrentAccountLocked(Guid? accountId)
    {
        if (accountId is not { } id || _disposed || _caller.CurrentAccountId != id) return false;
        if (_cacheAccountId != id)
        {
            if (_cacheAccountId is not null) ResetLocked();
            _cacheAccountId = id;
        }
        return true;
    }

    /// <summary>Requiere <see cref="_sync"/>.</summary>
    private bool CacheBelongsToCurrentAccountLocked()
    {
        if (_cacheAccountId is null) return false;
        if (_cacheAccountId == _caller.CurrentAccountId) return true;
        ResetLocked();
        _cacheAccountId = null;
        return false;
    }

    /// <summary>Requiere <see cref="_sync"/>.</summary>
    private void ResetLocked()
    {
        _items = null;
        _itemsRetrievedAtUtc = default;
        _details.Clear();
        _sentSets.Clear();
        _submissionClosed.Clear();
        _listVersion++;
        _detailVersion++;
    }

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        lock (_sync)
        {
            ResetLocked();
            _cacheAccountId = null;
        }
        _logger.LogDebug("La cuenta cambió; se vacía la caché de retos.");
        // Con otra cuenta, sus retos pueden necesitar las sesiones de este dispositivo.
        if (e is AccountChangedEventArgs { Reason: AccountChangeReason.SignedIn }) RequestContributionSync();
    }

    public void Dispose()
    {
        lock (_syncGate)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                ResetLocked();
                _cacheAccountId = null;
            }
            _nextSync?.TrySetResult(ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable));
            _nextSync = null;
        }
        _caller.AccountChanged -= OnAccountChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    // ---------- Errores ----------

    private ChallengesResult MapFailure<T>(AuthenticatedCallResult<T> call, string operation)
    {
        if (call.ApiError is { } error) return FromApiError(error, operation);
        if (call.IsAccountMismatch) return ChallengesResult.Failure(ChallengesResultStatus.AccountChanged);
        var status = call.SessionFailure switch
        {
            AccountResultStatus.NotSignedIn => ChallengesResultStatus.NotSignedIn,
            AccountResultStatus.SessionExpired => ChallengesResultStatus.SessionExpired,
            AccountResultStatus.StorageFailed => ChallengesResultStatus.StorageFailed,
            AccountResultStatus.NoNetwork => ChallengesResultStatus.NoNetwork,
            AccountResultStatus.ServerNotConfigured => ChallengesResultStatus.ServerNotConfigured,
            AccountResultStatus.TooManyRequests => ChallengesResultStatus.TooManyRequests,
            _ => ChallengesResultStatus.ServerUnavailable
        };
        _logger.LogInformation("Operación de retos sin sesión utilizable ({Operation}): {Session} → {Result}.",
            operation, call.SessionFailure, status);
        return ChallengesResult.Failure(status);
    }

    private ChallengesResult FromApiError(ApiException ex, string operation)
    {
        var result = ex.Kind switch
        {
            ApiErrorKind.NoNetwork => ChallengesResult.Failure(ChallengesResultStatus.NoNetwork),
            ApiErrorKind.ServerNotConfigured => ChallengesResult.Failure(ChallengesResultStatus.ServerNotConfigured),
            ApiErrorKind.TooManyRequests => new ChallengesResult { Status = ChallengesResultStatus.TooManyRequests, RetryAfter = ex.RetryAfter },
            _ when ex.Is(ApiErrorKind.Validation, ApiErrorCodes.InvalidTimeZone) => ChallengesResult.Failure(ChallengesResultStatus.InvalidTimeZone),
            _ when ex.Is(ApiErrorKind.Validation, ApiErrorCodes.NotFriends) => ChallengesResult.Failure(ChallengesResultStatus.NotFriends),
            ApiErrorKind.Validation => new ChallengesResult
            {
                Status = ChallengesResultStatus.ValidationFailed, FieldErrors = NormalizeFieldErrors(ex.FieldErrors)
            },
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.NotFound) => ChallengesResult.Failure(ChallengesResultStatus.NotFound),
            _ when ex.Is(ApiErrorKind.Forbidden, ApiErrorCodes.Forbidden) => ChallengesResult.Failure(ChallengesResultStatus.Forbidden),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ChallengeLimit) => ChallengesResult.Failure(ChallengesResultStatus.ChallengeLimit),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ParticipantLimit) => ChallengesResult.Failure(ChallengesResultStatus.ParticipantLimit),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ChallengeStarted) => ChallengesResult.Failure(ChallengesResultStatus.ChallengeStarted),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ChallengeEnded) => ChallengesResult.Failure(ChallengesResultStatus.ChallengeEnded),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.AccountBlocked) => ChallengesResult.Failure(ChallengesResultStatus.AccountBlocked),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.BlockedByAccount) => ChallengesResult.Failure(ChallengesResultStatus.BlockedByAccount),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.SubmissionClosed) => ChallengesResult.Failure(ChallengesResultStatus.SubmissionClosed),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ChallengeNotStarted) => ChallengesResult.Failure(ChallengesResultStatus.ChallengeNotStarted),
            // 401/403/404 sin un code conocido (plataforma, proxy o servidor sin el endpoint), 5xx, tiempo agotado...
            _ => ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable)
        };
        _logger.LogInformation("Operación de retos fallida ({Operation}): {Kind} ({Status}, code {Code}) → {Result}.",
            operation, ex.Kind, ex.StatusCode, ex.Code, result.Status);
        return result;
    }

    /// <summary>Lleva las claves del servidor («Title», «$.goalMinutes», «request.StartDate»…) a <see cref="ChallengeFields"/>.</summary>
    private static Dictionary<string, IReadOnlyList<string>> NormalizeFieldErrors(IReadOnlyDictionary<string, string[]> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, messages) in errors)
        {
            var name = key[(key.LastIndexOf('.') + 1)..];
            var bracket = name.IndexOf('[', StringComparison.Ordinal);
            if (bracket > 0) name = name[..bracket];
            var field = KnownFields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)) ?? key;
            result[field] = result.TryGetValue(field, out var existing) ? (string[])[.. existing, .. messages] : messages;
        }
        return result;
    }

    private static void AddError(Dictionary<string, IReadOnlyList<string>> errors, string field, string? message)
    {
        if (message is not null) errors[field] = new[] { message };
    }

    private static ChallengesResult Invalid(string field, string message) => new()
    {
        Status = ChallengesResultStatus.ValidationFailed,
        FieldErrors = new Dictionary<string, IReadOnlyList<string>> { [field] = new[] { message } }
    };

    private ChallengesResult<T> UnknownValues<T>(string operation)
    {
        _logger.LogWarning("Reto con un estado desconocido para esta versión de la app ({Operation}).", operation);
        return ChallengesResult<T>.From(ChallengesResult.Failure(ChallengesResultStatus.ServerUnavailable));
    }

    private static ChallengesResult<T> AccountChanged<T>() =>
        ChallengesResult<T>.From(ChallengesResult.Failure(ChallengesResultStatus.AccountChanged));

    private static void ThrowIfEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador no puede estar vacío.", paramName);
    }
}
