using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Singleton a propósito: conserva en memoria el estado confirmado de los logros compartidos, la actividad cargada y los
/// perfiles de amistades, y serializa el vaciado de la cola. La cola vive en SQLite (<see cref="SocialOutboxEntry"/>);
/// nada más se guarda en disco salvo un espejo de los dos ajustes de compartir automático en <see cref="IPreferences"/>
/// (para decidir sin conexión tras reiniciar; la fuente de verdad sigue siendo el servidor vía <see cref="IFriendsService"/>).
/// <para>
/// Aislamiento entre cuentas: como <see cref="FriendsService"/>, la caché va ligada a <see cref="_cacheAccountId"/>,
/// <see cref="IAuthenticatedApiCaller.AccountChanged"/> la vacía y cada respuesta se descarta si la cuenta ya no es la
/// vigente. Las llamadas ligadas a una cuenta (cola, reacciones, paginar la actividad, vitrina) usan la sobrecarga de
/// <see cref="IAuthenticatedApiCaller"/> con cuenta esperada: nunca salen con el token de otra. Los avisos de cambio de
/// cuenta se procesan en orden; al cerrar sesión o eliminar la cuenta se borran las filas que no son de la cuenta
/// vigente al procesarlo (todas si no hay sesión); al entrar con otra cuenta se descartan las de las demás.
/// </para>
/// <para>
/// Cola: primero las retiradas; los fallos propios de una fila se anotan y se sigue con la siguiente; solo cortan el
/// vaciado la falta de red o servidor, la sesión, 429 y los fallos generales del servidor. Una fila se descarta al llegar
/// a <see cref="MaxOutboxAttempts"/> intentos propios; los fallos generales solo anotan el error y no cuentan (con la API
/// caída, abrir la app muchas veces no debe perder una retirada).
/// </para>
/// <para>
/// Vitrina: las publicaciones se serializan y se agrupan (gana la última). Se republica la vitrina local al confirmar un
/// logro destacado y la primera vez que se vacía la cola de una cuenta en la ejecución.
/// </para>
/// <para>
/// Concurrencia: <see cref="_sync"/> solo protege memoria. <see cref="_queueLock"/> serializa las escrituras de la cola
/// (encolar, confirmar, anotar fallos) y nunca se retiene durante una petición HTTP: tras enviar una operación, solo se
/// borra si la fila sigue siendo esa misma operación (si el usuario la cambió entretanto, la nueva se conserva). El
/// vaciado es único: <see cref="_flushTask"/> corre de uno en uno y vuelve a leer la cola si se pidió otro mientras tanto.
/// </para>
/// </summary>
public sealed class SharingService : ISharingService, ISharingSignals, IDisposable
{
    /// <summary>Clave del espejo de los ajustes de compartir automático: <c>{accountId:D}|{0/1}|{0/1}</c>.</summary>
    internal const string AutoShareMirrorKey = "sharing.autoShare";

    /// <summary>
    /// Intentos fallidos a partir de los cuales una fila de la cola se descarta (con log): una operación que el servidor
    /// rechaza siempre no puede quedarse para siempre.
    /// </summary>
    internal const int MaxOutboxAttempts = 10;

    /// <summary>La API no admite publicaciones anteriores a esta fecha.</summary>
    private static readonly DateTime MinOccurredAtUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Conexion _api;
    private readonly IAuthenticatedApiCaller _caller;
    private readonly IAccountService _accounts;
    private readonly IFriendsService _friends;
    private readonly DBManager _db;
    private readonly IPreferences _preferences;
    private readonly TimeProvider _time;
    private readonly ILogger<SharingService> _logger;
    private readonly CancellationTokenSource _lifetime = new();

    private readonly Lock _sync = new();
    // Estado protegido por _sync. Invariante: si hay datos en caché, _cacheAccountId no es null.
    private Guid? _cacheAccountId;
    private HashSet<string>? _sharedAchievements;
    private long _sharedVersion;
    private List<ActivityItem>? _feedItems;
    private string? _feedNextCursor;
    private DateTimeOffset _feedRetrievedAtUtc;
    private readonly Dictionary<Guid, FriendProfile> _profiles = [];
    private bool _disposed;

    private readonly SemaphoreSlim _queueLock = new(1, 1);
    // Protegido por _queueLock: cuenta para la que ya se descartaron las operaciones de otras cuentas en esta ejecución.
    private Guid? _purgedForAccount;

    private readonly Lock _flushGate = new();
    private Task? _flushTask;
    private bool _flushRequested;

    private readonly Lock _backgroundLock = new();
    private readonly HashSet<Task> _background = [];

    // Cadena única de los avisos de cambio de cuenta (protegida por _backgroundLock): se procesan en el orden en que llegan.
    private Task _accountChangeTail = Task.CompletedTask;

    // Publicaciones de vitrina serializadas y agrupadas (protegido por _showcaseGate): solo corre un PUT a la vez y,
    // mientras tanto, se guarda únicamente la última petición; quien esperaba una anterior recibe el resultado de esa.
    private readonly Lock _showcaseGate = new();
    private ShowcaseRequest? _showcaseNext;
    private List<TaskCompletionSource<SharingResult<IReadOnlyList<string>>>> _showcaseWaiters = [];
    private Task? _showcaseWorker;
    // Protegido por _sync: cuenta cuya vitrina ya se publicó desde este dispositivo en esta ejecución.
    private Guid? _showcaseSyncedFor;

    /// <summary>Petición de vitrina: <see cref="Ids"/> null = los destacados locales leídos al publicar.</summary>
    private sealed record ShowcaseRequest(IReadOnlyList<string>? Ids, Guid? AccountId);

    public SharingService(Conexion api, IAuthenticatedApiCaller caller, IAccountService accounts, IFriendsService friends,
        DBManager db, IPreferences preferences, TimeProvider time, ILogger<SharingService> logger)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(friends);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _caller = caller;
        _accounts = accounts;
        _friends = friends;
        _db = db;
        _preferences = preferences;
        _time = time;
        _logger = logger;
        _caller.AccountChanged += OnAccountChanged;
        _friends.RelationshipEnded += OnRelationshipEnded;
        _friends.PrivacyChanged += OnPrivacyChanged;
    }

    public event EventHandler? SharingStateChanged;

    public event EventHandler? ActivityChanged;

    // ---------- Estado propio ----------

    public async Task<SharingResult<MySharingState>> GetMySharingStateAsync(bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var account = await ResolveAccountAsync(cancellationToken).ConfigureAwait(false);
        if (account is not { } accountId) return SharingResult<MySharingState>.From(SharingResult.Failure(SharingResultStatus.NotSignedIn));

        var confirmed = forceRefresh ? null : GetCachedShared();
        SharingResult? failure = null;
        if (confirmed is null)
        {
            var fetched = await FetchSharedAchievementsAsync(accountId, cancellationToken).ConfigureAwait(false);
            if (fetched.IsSuccess) confirmed = fetched.Value;
            else
            {
                if (fetched.Status == SharingResultStatus.AccountChanged) return SharingResult<MySharingState>.From(fetched);
                failure = fetched;
                confirmed = GetCachedShared();
            }
        }

        var queue = await _db.GetSocialOutboxAsync(Key(accountId)).ConfigureAwait(false);
        var state = BuildState(confirmed, queue);
        return failure is null ? SharingResult<MySharingState>.Ok(state) : SharingResult<MySharingState>.From(failure, state);
    }

    /// <summary>Logros con publicación confirmada por el servidor; actualiza la caché si la cuenta sigue siendo la misma.</summary>
    private async Task<SharingResult<IReadOnlySet<string>>> FetchSharedAchievementsAsync(Guid accountId,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            long version;
            lock (_sync) version = _sharedVersion;
            var call = await _caller.CallAuthenticatedAsync(accountId,
                (token, ct) => _api.GetMyPostsAsync(token, SocialPostKind.Achievement, ct), cancellationToken).ConfigureAwait(false);
            if (!call.IsSuccess) return SharingResult<IReadOnlySet<string>>.From(MapFailure(call, "estado propio"));

            var fresh = call.Value!.Items
                .Where(p => PostKinds.Parse(p.Kind) == SocialPostKind.Achievement && p.AchievementId is not null)
                .Select(p => p.AchievementId!)
                .ToHashSet(StringComparer.Ordinal);
            lock (_sync)
            {
                if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<IReadOnlySet<string>>();
                if (_sharedVersion == version)
                {
                    _sharedAchievements = fresh;
                    return SharingResult<IReadOnlySet<string>>.Ok(fresh);
                }
            }
            // Se confirmó un envío durante la consulta: puede que la respuesta no lo refleje.
            if (attempt > 0) return SharingResult<IReadOnlySet<string>>.Ok(fresh);
        }
    }

    private static MySharingState BuildState(IReadOnlySet<string>? confirmed, IReadOnlyList<SocialOutboxEntry> queue)
    {
        var pending = queue.Where(e => e.Kind == SocialPostKind.Achievement && e.AchievementId is not null)
            .GroupBy(e => e.AchievementId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Operation, StringComparer.Ordinal);
        var states = new Dictionary<string, AchievementShareState>(StringComparer.Ordinal);
        foreach (var definition in AchievementCatalog.All)
        {
            states[definition.Id] = pending.TryGetValue(definition.Id, out var operation)
                ? operation == SocialOutboxOperation.Publish ? AchievementShareState.Pending : AchievementShareState.NotShared
                : confirmed?.Contains(definition.Id) == true ? AchievementShareState.Shared : AchievementShareState.NotShared;
        }
        return new MySharingState(states, confirmed is not null);
    }

    // ---------- Compartir y retirar (cola) ----------

    public async Task<SharingResult> ShareAchievementAsync(string achievementId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(achievementId);
        if (!AchievementCatalog.IsKnown(achievementId)) return SharingResult.Failure(SharingResultStatus.NotUnlocked);
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId)
            return SharingResult.Failure(SharingResultStatus.NotSignedIn);

        var unlocks = await _db.GetAchievementUnlocksAsync().ConfigureAwait(false);
        var unlock = unlocks.FirstOrDefault(u => string.Equals(u.AchievementId, achievementId, StringComparison.Ordinal));
        if (unlock is null) return SharingResult.Failure(SharingResultStatus.NotUnlocked);

        return await EnqueueAndFlushAsync(accountId, AchievementPublish(accountId, achievementId, unlock.RecognizedAtUtc),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<SharingResult> RetractAchievementAsync(string achievementId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(achievementId);
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId)
            return SharingResult.Failure(SharingResultStatus.NotSignedIn);

        var postId = SocialPostId.ForAchievement(accountId, achievementId);
        var entry = new SocialOutboxEntry
        {
            PostId = postId.ToString("D"), Operation = SocialOutboxOperation.Retract, Kind = SocialPostKind.Achievement,
            AchievementId = achievementId, OccurredAtUtc = _time.GetUtcNow().UtcDateTime
        };
        var result = await EnqueueAndFlushAsync(accountId, entry, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess) RemoveFromFeed(accountId, postId);
        return result;
    }

    public async Task<SharingResult> ShareWeeklyGoalAsync(DateOnly weekStart, int goalMinutes, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().Date);
        if (weekStart.DayOfWeek != DayOfWeek.Monday || weekStart > today || !StudyStatsService.IsValidWeeklyGoal(goalMinutes))
            return SharingResult.Failure(SharingResultStatus.ValidationFailed);
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId)
            return SharingResult.Failure(SharingResultStatus.NotSignedIn);

        return await EnqueueAndFlushAsync(accountId, WeeklyGoalPublish(accountId, weekStart, goalMinutes), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<SharingResult> RetractPostAsync(ActivityItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.IsOwn) throw new ArgumentException("Solo se pueden retirar las publicaciones propias.", nameof(item));
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId)
            return SharingResult.Failure(SharingResultStatus.NotSignedIn);
        if (item.AuthorAccountId != accountId) return SharingResult.Failure(SharingResultStatus.AccountChanged);

        var entry = new SocialOutboxEntry
        {
            PostId = item.PostId.ToString("D"), Operation = SocialOutboxOperation.Retract, Kind = item.Kind,
            AchievementId = item.AchievementId, WeekStart = item.WeekStart is { } w ? WeekKey(w) : null,
            GoalMinutes = item.GoalMinutes, OccurredAtUtc = _time.GetUtcNow().UtcDateTime
        };
        var result = await EnqueueAndFlushAsync(accountId, entry, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess) RemoveFromFeed(accountId, item.PostId);
        return result;
    }

    private async Task<SharingResult> EnqueueAndFlushAsync(Guid accountId, SocialOutboxEntry entry, CancellationToken cancellationToken)
    {
        if (!await EnqueueAsync(accountId, entry, cancellationToken).ConfigureAwait(false))
            return SharingResult.Failure(SharingResultStatus.AccountChanged);
        RaiseSharingStateChanged();
        RequestFlush();
        return SharingResult.Ok();
    }

    /// <summary>Encola si <paramref name="accountId"/> sigue siendo la cuenta vigente. false si cambió.</summary>
    private async Task<bool> EnqueueAsync(Guid accountId, SocialOutboxEntry entry, CancellationToken cancellationToken)
    {
        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_caller.CurrentAccountId != accountId) return false;
            entry.AccountId = Key(accountId);
            entry.EnqueuedAtUtc = _time.GetUtcNow().UtcDateTime;
            entry.Attempts = 0;
            entry.LastError = null;
            await _db.EnqueueSocialAsync(entry).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    private SocialOutboxEntry AchievementPublish(Guid accountId, string achievementId, DateTime unlockedAtUtc) => new()
    {
        PostId = SocialPostId.ForAchievement(accountId, achievementId).ToString("D"),
        Operation = SocialOutboxOperation.Publish,
        Kind = SocialPostKind.Achievement,
        AchievementId = achievementId,
        OccurredAtUtc = ClampOccurred(unlockedAtUtc)
    };

    private SocialOutboxEntry WeeklyGoalPublish(Guid accountId, DateOnly weekStart, int goalMinutes) => new()
    {
        PostId = SocialPostId.ForWeeklyGoal(accountId, weekStart).ToString("D"),
        Operation = SocialOutboxOperation.Publish,
        Kind = SocialPostKind.WeeklyGoal,
        WeekStart = WeekKey(weekStart),
        GoalMinutes = goalMinutes,
        OccurredAtUtc = _time.GetUtcNow().UtcDateTime
    };

    /// <summary>Dentro del rango que admite la API: no anterior a 2026 ni posterior a ahora.</summary>
    private DateTime ClampOccurred(DateTime value)
    {
        var utc = SharingApiDates.AsUtc(value);
        var now = _time.GetUtcNow().UtcDateTime;
        if (utc > now) utc = now;
        return utc < MinOccurredAtUtc ? MinOccurredAtUtc : utc;
    }

    // ---------- Vaciado de la cola ----------

    public Task FlushOutboxAsync(CancellationToken cancellationToken = default) => StartFlush().WaitAsync(cancellationToken);

    public void RequestFlush() => _ = StartFlush();

    /// <summary>Marca que hay que leer la cola y arranca el bucle si no corre. La tarea devuelta nunca falla.</summary>
    private Task StartFlush()
    {
        lock (_flushGate)
        {
            if (_disposed) return Task.CompletedTask;
            _flushRequested = true;
            return _flushTask ??= Task.Run(FlushLoopAsync);
        }
    }

    private async Task FlushLoopAsync()
    {
        while (true)
        {
            CancellationToken token;
            lock (_flushGate)
            {
                if (!_flushRequested || _disposed)
                {
                    _flushTask = null;
                    return;
                }
                _flushRequested = false;
                token = _lifetime.Token;
            }
            try
            {
                await FlushOnceAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _logger.LogDebug("Vaciado de la cola social detenido al liberar el servicio.");
            }
            catch (Exception ex)
            {
                // Fallo local (SQLite, almacén...): las filas siguen en la cola para el próximo disparador.
                _logger.LogError(ex, "Fallo inesperado al vaciar la cola social.");
            }
        }
    }

    private async Task FlushOnceAsync(CancellationToken cancellationToken)
    {
        if (!_api.IsConfigured) return;
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId) return;
        await PurgeOtherAccountsAsync(accountId, cancellationToken).ConfigureAwait(false);

        // Las retiradas van primero: una publicación que falla nunca debe retrasar quitar algo (privacidad).
        var entries = (await _db.GetSocialOutboxAsync(Key(accountId)).ConfigureAwait(false))
            .OrderBy(e => e.Operation == SocialOutboxOperation.Retract ? 0 : 1)
            .ToList();
        HashSet<string>? featured = null;
        var republishShowcase = false;
        var completed = true;
        foreach (var entry in entries)
        {
            if (_caller.CurrentAccountId != accountId) return;
            if (entry.Attempts >= MaxOutboxAttempts)
            {
                _logger.LogWarning("Operación social descartada tras {Attempts} intentos ({Operation} {Kind}): {Reason}.",
                    entry.Attempts, entry.Operation, entry.Kind, entry.LastError);
                await RemoveIfUnchangedAsync(accountId, entry).ConfigureAwait(false);
                RaiseSharingStateChanged();
                continue;
            }
            var outcome = await SendAsync(accountId, entry, cancellationToken).ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case SendOutcomeKind.Sent:
                    await RemoveIfUnchangedAsync(accountId, entry).ConfigureAwait(false);
                    ApplyConfirmed(accountId, entry);
                    RaiseSharingStateChanged();
                    if (entry is { Operation: SocialOutboxOperation.Publish, Kind: SocialPostKind.Achievement, AchievementId: { } id })
                    {
                        featured ??= (await GetLocalFeaturedAsync().ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
                        republishShowcase |= featured.Contains(id);
                    }
                    break;
                case SendOutcomeKind.Discard:
                    _logger.LogWarning("Operación social descartada ({Operation} {Kind}): {Reason}.", entry.Operation, entry.Kind, outcome.Reason);
                    await RemoveIfUnchangedAsync(accountId, entry).ConfigureAwait(false);
                    RaiseSharingStateChanged();
                    break;
                case SendOutcomeKind.RetryNext:
                    if (await MarkFailedIfUnchangedAsync(accountId, entry, outcome.Reason).ConfigureAwait(false))
                        RaiseSharingStateChanged();
                    break;
                case SendOutcomeKind.RetryLater:
                    await NoteGeneralFailureIfUnchangedAsync(accountId, entry, outcome.Reason).ConfigureAwait(false);
                    completed = false;
                    break;
                default:
                    completed = false;
                    break;
            }
            if (!completed) break;
        }

        // Vitrina: tras confirmar un logro destacado, o la primera vez que la cola de esta cuenta se vacía en esta ejecución.
        bool firstForAccount;
        lock (_sync) firstForAccount = _showcaseSyncedFor != accountId;
        if (republishShowcase || completed && firstForAccount) RequestLocalShowcasePublish(accountId);
    }

    private async Task PurgeOtherAccountsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_purgedForAccount == accountId) return;
            await _db.DeleteSocialOutboxExceptAsync(Key(accountId)).ConfigureAwait(false);
            _purgedForAccount = accountId;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>
    /// Sent: confirmada. Discard: definitiva, se quita. RetryNext: fallo de esta fila (se anota y se sigue con la
    /// siguiente). RetryLater: fallo general, no atribuible a la fila (se anota el error sin contar intento y se corta el
    /// vaciado). Stop: no hubo intento (sin red, sin
    /// servidor, sin sesión o cuenta cambiada); se corta sin anotar.
    /// </summary>
    private enum SendOutcomeKind { Sent, Discard, RetryNext, RetryLater, Stop }

    private readonly record struct SendOutcome(SendOutcomeKind Kind, string? Reason = null);

    private async Task<SendOutcome> SendAsync(Guid accountId, SocialOutboxEntry entry, CancellationToken cancellationToken)
    {
        AuthenticatedCallResult<bool> call;
        if (entry.Operation == SocialOutboxOperation.Retract)
        {
            if (!Guid.TryParse(entry.PostId, out var postId)) return new(SendOutcomeKind.Discard, "id no válido");
            call = await _caller.CallAuthenticatedAsync(accountId,
                NoContent((token, ct) => _api.DeletePostAsync(token, postId, ct)), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (ToCreateRequest(entry) is not { } request) return new(SendOutcomeKind.Discard, "datos locales no válidos");
            call = await PostAsync(accountId, request, cancellationToken).ConfigureAwait(false);
            // Reloj del dispositivo adelantado frente a un servidor antiguo: se reenvía una vez con la hora actual.
            if (IsOccurredAtRejected(call.ApiError))
            {
                _logger.LogInformation("La API rechazó la fecha de la publicación; se reenvía con la hora actual.");
                call = await PostAsync(accountId, request with { OccurredAtUtc = _time.GetUtcNow().UtcDateTime },
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (call.IsSuccess) return call.AccountId == accountId ? new(SendOutcomeKind.Sent) : new(SendOutcomeKind.Stop);
        if (call.IsAccountMismatch)
        {
            _logger.LogInformation("Cola social en pausa: la cuenta cambió antes del envío.");
            return new(SendOutcomeKind.Stop);
        }
        if (call.SessionFailure is { } session)
        {
            _logger.LogInformation("Cola social en pausa: sin sesión utilizable ({Session}).", session);
            return new(SendOutcomeKind.Stop);
        }
        return Classify(call.ApiError!);
    }

    private Task<AuthenticatedCallResult<bool>> PostAsync(Guid accountId, CreatePostRequest request, CancellationToken cancellationToken) =>
        _caller.CallAuthenticatedAsync(accountId, NoContent((token, ct) => _api.CreatePostAsync(token, request, ct)), cancellationToken);

    /// <summary>400 <c>validation_failed</c> cuyo único campo con error es <c>occurredAtUtc</c>.</summary>
    private static bool IsOccurredAtRejected(ApiException? error) =>
        error is { Kind: ApiErrorKind.Validation, Code: ApiErrorCodes.ValidationFailed, FieldErrors.Count: 1 } &&
        error.FieldErrors.Keys.Single().Equals("occurredAtUtc", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 400 y 409 (incluido <c>conflict</c>, id de otra cuenta) son definitivos: reintentar daría lo mismo. Sin red o sin
    /// servidor no hubo intento. 429, tiempo agotado, servidor inalcanzable y 502/503/504 afectan a todas las filas: se
    /// anota el error sin contar intento y se corta. El resto (500 y otros 5xx, respuesta fuera de contrato, 401/403/404 sin code) se
    /// considera propio de la fila: se anota y se sigue con la siguiente.
    /// </summary>
    private static SendOutcome Classify(ApiException error)
    {
        var reason = $"{error.Kind} {error.StatusCode} {error.Code}".TrimEnd();
        return error.Kind switch
        {
            ApiErrorKind.NoNetwork or ApiErrorKind.ServerNotConfigured => new(SendOutcomeKind.Stop, reason),
            ApiErrorKind.Validation or ApiErrorKind.Conflict => new(SendOutcomeKind.Discard, reason),
            ApiErrorKind.TooManyRequests or ApiErrorKind.Timeout or ApiErrorKind.Unreachable => new(SendOutcomeKind.RetryLater, reason),
            ApiErrorKind.ServerError when error.StatusCode is 502 or 503 or 504 => new(SendOutcomeKind.RetryLater, reason),
            _ => new(SendOutcomeKind.RetryNext, reason)
        };
    }

    private static CreatePostRequest? ToCreateRequest(SocialOutboxEntry entry)
    {
        if (!Guid.TryParse(entry.PostId, out var id)) return null;
        var occurred = SharingApiDates.AsUtc(entry.OccurredAtUtc);
        return entry.Kind switch
        {
            SocialPostKind.Achievement when entry.AchievementId is { } achievementId && AchievementCatalog.IsKnown(achievementId) =>
                new CreatePostRequest(id, PostKinds.Achievement, achievementId, null, null, occurred),
            SocialPostKind.WeeklyGoal when entry.WeekStart is { } week && entry.GoalMinutes is { } minutes &&
                                           StudyStatsService.IsValidWeeklyGoal(minutes) &&
                                           DateOnly.TryParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) =>
                new CreatePostRequest(id, PostKinds.WeeklyGoal, null, week, minutes, occurred),
            _ => null
        };
    }

    /// <summary>Quita la fila solo si sigue siendo la operación enviada (el usuario puede haberla cambiado durante el envío).</summary>
    private async Task RemoveIfUnchangedAsync(Guid accountId, SocialOutboxEntry sent)
    {
        await _queueLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (await IsUnchangedLockedAsync(accountId, sent).ConfigureAwait(false))
                await _db.RemoveSocialOutboxAsync(sent.PostId).ConfigureAwait(false);
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>
    /// Anota el intento fallido si la fila sigue siendo la enviada; si con él llega a <see cref="MaxOutboxAttempts"/>, la
    /// descarta. true si se descartó.
    /// </summary>
    private async Task<bool> MarkFailedIfUnchangedAsync(Guid accountId, SocialOutboxEntry sent, string? reason)
    {
        await _queueLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (await GetIfUnchangedLockedAsync(accountId, sent).ConfigureAwait(false) is not { } current) return false;
            if (current.Attempts + 1 >= MaxOutboxAttempts)
            {
                _logger.LogWarning("Operación social descartada tras {Attempts} intentos ({Operation} {Kind}): {Reason}.",
                    current.Attempts + 1, sent.Operation, sent.Kind, reason);
                await _db.RemoveSocialOutboxAsync(sent.PostId).ConfigureAwait(false);
                return true;
            }
            _logger.LogInformation("Operación social pendiente de reintento ({Operation} {Kind}): {Reason}.", sent.Operation, sent.Kind, reason);
            await _db.MarkSocialOutboxFailedAsync(sent.PostId, reason).ConfigureAwait(false);
            return false;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>
    /// Fallo general (no atribuible a la fila): anota el error si la fila sigue siendo la enviada, sin sumar intento. Así
    /// una caída larga de la API no agota los intentos ni descarta nada, sobre todo las retiradas (privacidad).
    /// </summary>
    private async Task NoteGeneralFailureIfUnchangedAsync(Guid accountId, SocialOutboxEntry sent, string? reason)
    {
        await _queueLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!await IsUnchangedLockedAsync(accountId, sent).ConfigureAwait(false)) return;
            _logger.LogInformation("Operación social en espera por un fallo general ({Operation} {Kind}): {Reason}.",
                sent.Operation, sent.Kind, reason);
            await _db.SetSocialOutboxLastErrorAsync(sent.PostId, reason).ConfigureAwait(false);
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <summary>Requiere <see cref="_queueLock"/>.</summary>
    private async Task<bool> IsUnchangedLockedAsync(Guid accountId, SocialOutboxEntry sent) =>
        await GetIfUnchangedLockedAsync(accountId, sent).ConfigureAwait(false) is not null;

    /// <summary>Requiere <see cref="_queueLock"/>. La fila actual si sigue siendo la misma operación; null si cambió o ya no está.</summary>
    private async Task<SocialOutboxEntry?> GetIfUnchangedLockedAsync(Guid accountId, SocialOutboxEntry sent)
    {
        var current = (await _db.GetSocialOutboxAsync(Key(accountId)).ConfigureAwait(false))
            .FirstOrDefault(e => string.Equals(e.PostId, sent.PostId, StringComparison.OrdinalIgnoreCase));
        return current is not null && current.Operation == sent.Operation ? current : null;
    }

    /// <summary>Refleja en la caché lo que el servidor acaba de confirmar.</summary>
    private void ApplyConfirmed(Guid accountId, SocialOutboxEntry sent)
    {
        if (sent.Kind != SocialPostKind.Achievement || sent.AchievementId is not { } achievementId) return;
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(accountId)) return;
            _sharedVersion++;
            if (_sharedAchievements is null) return;
            if (sent.Operation == SocialOutboxOperation.Publish) _sharedAchievements.Add(achievementId);
            else _sharedAchievements.Remove(achievementId);
        }
    }

    // ---------- Actividad, perfiles, reacciones y vitrina ----------

    public async Task<SharingResult<ActivityPage>> GetFeedAsync(string? cursor = null, CancellationToken cancellationToken = default)
    {
        AuthenticatedCallResult<FeedResponse> call;
        if (cursor is null)
        {
            call = await _caller.CallAuthenticatedAsync(
                (token, ct) => _api.GetFeedAsync(token, null, null, ct), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // El cursor es de la actividad cargada: solo vale con la cuenta de esa caché (sin caché, la cuenta cambió).
            if (GetCacheAccount() is not { } owner) return AccountChanged<ActivityPage>();
            call = await _caller.CallAuthenticatedAsync(owner,
                (token, ct) => _api.GetFeedAsync(token, cursor, null, ct), cancellationToken).ConfigureAwait(false);
        }
        if (!call.IsSuccess)
            return SharingResult<ActivityPage>.From(MapFailure(call, "actividad"), cursor is null ? GetCachedFeed() : null);

        var response = call.Value!;
        var items = await ExcludePendingRetractsAsync(call.AccountId,
            response.Items.Select(ToActivityItem).OfType<ActivityItem>().ToList()).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<ActivityPage>();
            if (cursor is null)
            {
                _feedItems = items;
                _feedNextCursor = response.NextCursor;
                _feedRetrievedAtUtc = now;
                return SharingResult<ActivityPage>.Ok(new ActivityPage(items.ToArray(), response.NextCursor, now));
            }
            if (_feedItems is not null && string.Equals(_feedNextCursor, cursor, StringComparison.Ordinal))
            {
                var known = _feedItems.Select(i => i.PostId).ToHashSet();
                _feedItems.AddRange(items.Where(i => known.Add(i.PostId)));
                _feedNextCursor = response.NextCursor;
                _feedRetrievedAtUtc = now;
                return SharingResult<ActivityPage>.Ok(new ActivityPage(_feedItems.ToArray(), response.NextCursor, now));
            }
            // La caché cambió entretanto (otra primera página): se devuelve la página sin mezclarla.
            return SharingResult<ActivityPage>.Ok(new ActivityPage(items.ToArray(), response.NextCursor, now));
        }
    }

    /// <summary>
    /// Quita las publicaciones propias con una retirada aún en la cola: el servidor puede devolverlas si la actividad se
    /// consulta antes de que el envío de la retirada llegue (p. ej. la recarga que provoca la propia retirada).
    /// </summary>
    private async Task<List<ActivityItem>> ExcludePendingRetractsAsync(Guid? accountId, List<ActivityItem> items)
    {
        if (accountId is not { } owner || !items.Any(i => i.IsOwn)) return items;
        var pending = (await _db.GetSocialOutboxAsync(Key(owner)).ConfigureAwait(false))
            .Where(e => e.Operation == SocialOutboxOperation.Retract)
            .Select(e => e.PostId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return pending.Count == 0 ? items : items.Where(i => !(i.IsOwn && pending.Contains(i.PostId.ToString("D")))).ToList();
    }

    public async Task<SharingResult<FriendProfile>> GetFriendProfileAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(accountId, nameof(accountId));
        var call = await _caller.CallAuthenticatedAsync(
            (token, ct) => _api.GetFriendProfileAsync(token, accountId, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess)
        {
            var failure = MapFailure(call, "perfil de amistad");
            if (failure.Status == SharingResultStatus.NotFound)
            {
                ForgetProfile(call.AccountId, accountId);
                return SharingResult<FriendProfile>.From(failure);
            }
            return SharingResult<FriendProfile>.From(failure, GetCachedProfile(accountId));
        }

        var response = call.Value!;
        var profile = new FriendProfile(response.AccountId, response.DisplayName,
            response.Showcase.Select(ToSharedPost).OfType<SharedPost>().ToArray(),
            response.Achievements.Select(ToSharedPost).OfType<SharedPost>().ToArray(),
            _time.GetUtcNow());
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<FriendProfile>();
            _profiles[accountId] = profile;
        }
        return SharingResult<FriendProfile>.Ok(profile);
    }

    public async Task<SharingResult<ReactionSummary>> ReactAsync(Guid postId, ReactionType? type, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(postId, nameof(postId));
        var request = type is { } t ? new SetReactionRequest(ReactionTypes.ToApiValue(t)) : null;
        // Se reacciona desde la actividad cargada: con la cuenta de esa caché, nunca con otra que haya entrado entretanto
        // (sin caché, la cuenta cambió).
        if (GetCacheAccount() is not { } owner) return AccountChanged<ReactionSummary>();
        var call = await _caller.CallAuthenticatedAsync(owner,
            (token, ct) => request is null
                ? _api.DeleteReactionAsync(token, postId, ct)
                : _api.SetReactionAsync(token, postId, request, ct),
            cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess)
        {
            var failure = MapFailure(call, "reaccionar");
            if (failure.Status == SharingResultStatus.NotFound) RemoveFromFeed(owner, postId, raise: false);
            return SharingResult<ReactionSummary>.From(failure);
        }

        var summary = ReactionSummary.From(call.Value!);
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<ReactionSummary>();
            if (_feedItems is not null)
            {
                var index = _feedItems.FindIndex(i => i.PostId == postId);
                if (index >= 0) _feedItems[index] = _feedItems[index] with { Reactions = summary };
            }
        }
        return SharingResult<ReactionSummary>.Ok(summary);
    }

    public async Task<SharingResult<IReadOnlyList<string>>> PublishShowcaseAsync(IReadOnlyList<string> achievementIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(achievementIds);
        if (achievementIds.Count > 3 || achievementIds.Distinct(StringComparer.Ordinal).Count() != achievementIds.Count ||
            achievementIds.Any(id => id is null || !AchievementCatalog.IsKnown(id)))
            throw new ArgumentException("Elige hasta tres logros distintos y conocidos.", nameof(achievementIds));

        return await EnqueueShowcase(new ShowcaseRequest(achievementIds.ToArray(), null))
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Republica en segundo plano la vitrina local de <paramref name="accountId"/> (agrupada con las demás).</summary>
    private void RequestLocalShowcasePublish(Guid accountId)
    {
        var task = EnqueueShowcase(new ShowcaseRequest(null, accountId));
        _ = task.ContinueWith(t =>
        {
            if (t.IsFaulted) _logger.LogWarning(t.Exception, "No se pudo republicar la vitrina.");
            else if (t.IsCompletedSuccessfully && !t.Result.IsSuccess)
                _logger.LogInformation("No se pudo republicar la vitrina: {Status}.", t.Result.Status);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Deja <paramref name="request"/> como la próxima publicación de vitrina (sustituye a la que esperaba) y arranca el
    /// trabajador si no corre. La tarea termina con el resultado de la publicación que la atendió.
    /// </summary>
    private Task<SharingResult<IReadOnlyList<string>>> EnqueueShowcase(ShowcaseRequest request)
    {
        var waiter = new TaskCompletionSource<SharingResult<IReadOnlyList<string>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_showcaseGate)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    waiter.SetCanceled();
                    return waiter.Task;
                }
            }
            _showcaseNext = request;
            _showcaseWaiters.Add(waiter);
            _showcaseWorker ??= Task.Run(ShowcaseLoopAsync);
        }
        return waiter.Task;
    }

    private async Task ShowcaseLoopAsync()
    {
        while (true)
        {
            ShowcaseRequest request;
            List<TaskCompletionSource<SharingResult<IReadOnlyList<string>>>> waiters;
            lock (_showcaseGate)
            {
                if (_showcaseNext is null)
                {
                    _showcaseWorker = null;
                    return;
                }
                request = _showcaseNext;
                waiters = _showcaseWaiters;
                _showcaseNext = null;
                _showcaseWaiters = [];
            }

            CancellationToken token;
            lock (_sync)
            {
                if (_disposed)
                {
                    foreach (var waiter in waiters) waiter.TrySetCanceled();
                    continue;
                }
                token = _lifetime.Token;
            }
            try
            {
                var result = await PublishShowcaseCoreAsync(request, token).ConfigureAwait(false);
                foreach (var waiter in waiters) waiter.TrySetResult(result);
            }
            catch (OperationCanceledException ex)
            {
                foreach (var waiter in waiters) waiter.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fallo inesperado al publicar la vitrina.");
                foreach (var waiter in waiters) waiter.TrySetException(ex);
            }
        }
    }

    private async Task<SharingResult<IReadOnlyList<string>>> PublishShowcaseCoreAsync(ShowcaseRequest request,
        CancellationToken cancellationToken)
    {
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId)
            return SharingResult<IReadOnlyList<string>>.From(SharingResult.Failure(SharingResultStatus.NotSignedIn));
        if (request.AccountId is { } bound && bound != accountId) return AccountChanged<IReadOnlyList<string>>();

        var achievementIds = request.Ids;
        if (achievementIds is null)
        {
            achievementIds = await GetLocalFeaturedAsync().ConfigureAwait(false);
            // Sin destacados locales no se republica: una vitrina vacía borraría la elegida en otro dispositivo.
            if (achievementIds.Count == 0)
            {
                lock (_sync) _showcaseSyncedFor = accountId;
                return SharingResult<IReadOnlyList<string>>.Ok([]);
            }
        }

        for (var attempt = 0; ; attempt++)
        {
            var shared = attempt == 0 ? GetCachedShared() : null;
            if (shared is null)
            {
                var fetched = await FetchSharedAchievementsAsync(accountId, cancellationToken).ConfigureAwait(false);
                if (!fetched.IsSuccess) return SharingResult<IReadOnlyList<string>>.From(fetched);
                shared = fetched.Value!;
            }

            var body = new UpdateShowcaseRequest(achievementIds.Where(shared.Contains).ToArray());
            var call = await _caller.CallAuthenticatedAsync(accountId,
                (token, ct) => _api.UpdateShowcaseAsync(token, body, ct), cancellationToken).ConfigureAwait(false);
            if (call.IsSuccess)
            {
                lock (_sync)
                {
                    if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<IReadOnlyList<string>>();
                    _showcaseSyncedFor = accountId;
                }
                return SharingResult<IReadOnlyList<string>>.Ok(call.Value!.AchievementIds.ToArray());
            }
            var failure = MapFailure(call, "vitrina");
            // La caché creía compartido algo que ya no lo está (p. ej. retirado desde otro dispositivo): se relee una vez.
            if (failure.Status != SharingResultStatus.NotShared || attempt > 0) return SharingResult<IReadOnlyList<string>>.From(failure);
        }
    }

    /// <summary>Destacados locales (en orden, sin repetidos y del catálogo, hasta 3).</summary>
    private async Task<IReadOnlyList<string>> GetLocalFeaturedAsync() =>
        (await _db.GetFeaturedAchievementsAsync().ConfigureAwait(false))
        .Select(f => f.AchievementId)
        .Where(AchievementCatalog.IsKnown)
        .Distinct(StringComparer.Ordinal)
        .Take(3)
        .ToArray();

    // ---------- Disparadores automáticos (ISharingSignals) ----------

    public void AchievementsUnlocked(IReadOnlyList<string> achievementIds)
    {
        ArgumentNullException.ThrowIfNull(achievementIds);
        if (achievementIds.Count == 0) return;
        var ids = achievementIds.Distinct(StringComparer.Ordinal).ToArray();
        RunInBackground(ct => AutoShareAchievementsAsync(ids, ct), "compartir logros nuevos");
    }

    public void StudySessionFinished(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.DurationSeconds <= 0) return;
        RunInBackground(ct => AutoShareWeeklyGoalAsync(session, ct), "compartir meta semanal");
    }

    private async Task AutoShareAchievementsAsync(IReadOnlyList<string> achievementIds, CancellationToken cancellationToken)
    {
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId) return;
        if (await ResolveAutoShareAsync(accountId, cancellationToken).ConfigureAwait(false) is not { AutoShareAchievements: true })
            return;

        // Solo logros de este dispositivo, no históricos y del catálogo: nunca de forma retroactiva.
        var unlocks = (await _db.GetAchievementUnlocksAsync().ConfigureAwait(false))
            .ToDictionary(u => u.AchievementId, StringComparer.Ordinal);
        var enqueued = 0;
        foreach (var id in achievementIds)
        {
            if (!AchievementCatalog.IsKnown(id) || !unlocks.TryGetValue(id, out var unlock) || unlock.IsHistorical) continue;
            if (!await EnqueueAsync(accountId, AchievementPublish(accountId, id, unlock.RecognizedAtUtc), cancellationToken).ConfigureAwait(false))
                return;
            enqueued++;
        }
        if (enqueued == 0) return;
        _logger.LogInformation("Se encolaron {Count} logros nuevos para compartir automáticamente.", enqueued);
        RaiseSharingStateChanged();
        RequestFlush();
    }

    private async Task AutoShareWeeklyGoalAsync(StudySession session, CancellationToken cancellationToken)
    {
        if (await ResolveAccountAsync(cancellationToken).ConfigureAwait(false) is not { } accountId) return;
        if (await GetWeeklyGoalJustMetAsync(session).ConfigureAwait(false) is not { } goal) return;
        if (await ResolveAutoShareAsync(accountId, cancellationToken).ConfigureAwait(false) is not { AutoShareWeeklyGoals: true })
            return;
        if (!await EnqueueAsync(accountId, WeeklyGoalPublish(accountId, goal.WeekStart, goal.Minutes), cancellationToken).ConfigureAwait(false))
            return;
        _logger.LogInformation("Se encoló la meta semanal cumplida para compartir automáticamente.");
        RaiseSharingStateChanged();
        RequestFlush();
    }

    /// <summary>
    /// Semana y minutos de la meta global si <paramref name="session"/> es de la semana actual y con ella el total pasa de
    /// no llegar a la meta a cumplirla. Mismo cálculo que <see cref="StudyStatsService"/> (todas las sesiones de la semana).
    /// </summary>
    private async Task<(DateOnly WeekStart, int Minutes)?> GetWeeklyGoalJustMetAsync(StudySession session)
    {
        var zone = _time.LocalTimeZone;
        var started = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.StartedAtUtc, DateTimeKind.Utc), zone);
        var monday = DBManager.WeekStartOf(started);
        if (monday != DBManager.WeekStartOf(_time.GetLocalNow().Date)) return null;

        var goals = await _db.GetWeeklyGoalsAsync().ConfigureAwait(false);
        var global = goals.FirstOrDefault(g => g.Id == WeeklyGoal.GlobalId);
        if (global is null || !StudyStatsService.IsValidWeeklyGoal(global.Minutes)) return null;

        var target = global.Minutes * 60L;
        long after = await _db.GetStudiedSecondsTotalAsync(StudyStatsService.ToUtc(monday, zone),
            StudyStatsService.ToUtc(monday.AddDays(7), zone)).ConfigureAwait(false);
        var before = after - session.DurationSeconds;
        return before < target && after >= target ? (DateOnly.FromDateTime(monday), global.Minutes) : null;
    }

    /// <summary>
    /// Ajustes de compartir automático: los del servidor (vía <see cref="IFriendsService"/>), o los últimos conocidos de
    /// esta cuenta (memoria o espejo). Null si no se conocen: entonces no se comparte nada.
    /// </summary>
    private async Task<PrivacySettings?> ResolveAutoShareAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var result = await _friends.GetPrivacyAsync(cancellationToken).ConfigureAwait(false);
        if (result.Value is { } settings && _caller.CurrentAccountId == accountId)
        {
            SaveMirror(accountId, settings);
            return settings;
        }
        var mirror = ReadMirror(accountId);
        if (mirror is null)
            _logger.LogInformation("Ajustes de compartir automático desconocidos ({Status}); no se comparte.", result.Status);
        return mirror;
    }

    private void SaveMirror(Guid accountId, PrivacySettings settings)
    {
        try
        {
            _preferences.Set(AutoShareMirrorKey,
                $"{accountId:D}|{(settings.AutoShareAchievements ? 1 : 0)}|{(settings.AutoShareWeeklyGoals ? 1 : 0)}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo guardar el espejo de compartir automático.");
        }
    }

    private PrivacySettings? ReadMirror(Guid accountId)
    {
        try
        {
            var parts = _preferences.Get<string?>(AutoShareMirrorKey, null)?.Split('|');
            if (parts is not { Length: 3 } || !Guid.TryParse(parts[0], out var owner) || owner != accountId) return null;
            // «Aceptar solicitudes» no se usa aquí: se deja en su valor por defecto del servidor.
            return new PrivacySettings(true, parts[1] == "1", parts[2] == "1");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer el espejo de compartir automático.");
            return null;
        }
    }

    private void ClearMirror()
    {
        try
        {
            _preferences.Remove(AutoShareMirrorKey);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo borrar el espejo de compartir automático.");
        }
    }

    // ---------- Eventos de cuenta y amistades ----------

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        lock (_sync)
        {
            ResetLocked();
            _cacheAccountId = null;
            _showcaseSyncedFor = null;
        }
        var reason = (e as AccountChangedEventArgs)?.Reason;
        _logger.LogDebug("La cuenta cambió ({Reason}); se vacía la caché social.", reason);
        EnqueueAccountChange(reason);
        RaiseSharingStateChanged();
        RaiseActivityChanged();
    }

    /// <summary>
    /// Encadena el tratamiento del aviso detrás de los anteriores: un cierre de sesión seguido de una entrada rápida se
    /// procesa en ese orden, nunca al revés.
    /// </summary>
    private void EnqueueAccountChange(AccountChangeReason? reason)
    {
        CancellationToken token;
        lock (_sync)
        {
            if (_disposed) return;
            token = _lifetime.Token;
        }
        lock (_backgroundLock)
        {
            // ForceYielding: el trabajo nunca corre en el hilo que lanzó el aviso (puede ser el de la UI).
            var task = ProcessAccountChangeAfterAsync(_accountChangeTail, reason, token);
            _accountChangeTail = task;
            TrackBackgroundLocked(task);
        }
    }

    private async Task ProcessAccountChangeAfterAsync(Task previous, AccountChangeReason? reason, CancellationToken cancellationToken)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        try
        {
            await HandleAccountChangedAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Tarea social cancelada al liberar el servicio (cambio de cuenta).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fallo en segundo plano de la capa social (cambio de cuenta).");
        }
    }

    /// <summary>
    /// Lee la cuenta vigente al procesar (no al recibir el aviso) y solo borra filas que no son de ella: un
    /// <see cref="AccountChangeReason.SignedOut"/> tratado tras entrar con otra cuenta no toca la cola de la nueva.
    /// </summary>
    private async Task HandleAccountChangedAsync(AccountChangeReason? reason, CancellationToken cancellationToken)
    {
        var signedOut = reason is AccountChangeReason.SignedOut or AccountChangeReason.AccountDeleted;
        Guid? current;
        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            current = _caller.CurrentAccountId;
            if (current is { } accountId)
            {
                await _db.DeleteSocialOutboxExceptAsync(Key(accountId)).ConfigureAwait(false);
                _purgedForAccount = accountId;
            }
            else if (signedOut)
            {
                await _db.ClearSocialOutboxAsync().ConfigureAwait(false);
                _purgedForAccount = null;
            }
        }
        finally
        {
            _queueLock.Release();
        }
        // El espejo es de una sola cuenta: se olvida al salir (si no hay otra sesión) o si era de otra.
        if (current is { } id ? ReadMirror(id) is null : signedOut) ClearMirror();
        if (current is not null) RequestFlush();
    }

    private void OnRelationshipEnded(object? sender, FriendRelationshipEndedEventArgs e)
    {
        bool changed;
        lock (_sync)
        {
            if (_cacheAccountId != e.OwnerAccountId) return;
            changed = _profiles.Remove(e.AccountId);
            if (_feedItems is not null) changed |= _feedItems.RemoveAll(i => i.AuthorAccountId == e.AccountId) > 0;
        }
        if (changed) RaiseActivityChanged();
    }

    private void OnPrivacyChanged(object? sender, PrivacySettingsChangedEventArgs e)
    {
        if (_caller.CurrentAccountId == e.AccountId) SaveMirror(e.AccountId, e.Settings);
    }

    public void Dispose()
    {
        lock (_flushGate)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                ResetLocked();
                _cacheAccountId = null;
            }
        }
        _caller.AccountChanged -= OnAccountChanged;
        _friends.RelationshipEnded -= OnRelationshipEnded;
        _friends.PrivacyChanged -= OnPrivacyChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    /// <summary>Espera a que terminen las tareas de segundo plano y el vaciado en curso (pruebas y diagnóstico). Nunca falla.</summary>
    internal async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_backgroundLock) running = _background.Where(t => !t.IsCompleted).ToArray();
            Task? flush;
            lock (_flushGate) flush = _flushTask;
            Task? showcase;
            lock (_showcaseGate) showcase = _showcaseWorker;
            Task[] pending = [.. running, .. flush is null ? [] : new[] { flush }, .. showcase is null ? [] : new[] { showcase }];
            if (pending.Length == 0) return;
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    // ---------- Utilidades ----------

    /// <summary>Trabajo de segundo plano que nunca lanza: los fallos se registran y no llegan al flujo de estudio.</summary>
    private void RunInBackground(Func<CancellationToken, Task> work, string operation)
    {
        CancellationToken token;
        lock (_sync)
        {
            if (_disposed) return;
            token = _lifetime.Token;
        }
        var task = Task.Run(async () =>
        {
            try
            {
                await work(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _logger.LogDebug("Tarea social cancelada al liberar el servicio ({Operation}).", operation);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fallo en segundo plano de la capa social ({Operation}).", operation);
            }
        });
        lock (_backgroundLock) TrackBackgroundLocked(task);
    }

    /// <summary>Requiere <see cref="_backgroundLock"/>. Registra la tarea para <see cref="WhenIdleAsync"/> hasta que termine.</summary>
    private void TrackBackgroundLocked(Task task)
    {
        _background.Add(task);
        _ = task.ContinueWith(t =>
        {
            lock (_backgroundLock) _background.Remove(t);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Cuenta vigente; si aún no se ha leído del almacén, la lee (una vez por ejecución). Null sin sesión.</summary>
    private async Task<Guid?> ResolveAccountAsync(CancellationToken cancellationToken) =>
        _caller.CurrentAccountId ?? (await _accounts.GetCurrentAsync(cancellationToken).ConfigureAwait(false))?.AccountId;

    /// <summary>
    /// Cuenta de la caché social (la de la actividad cargada). Null si no hay caché: se vació por un cambio de cuenta y lo
    /// cargado ya no vale con la vigente.
    /// </summary>
    private Guid? GetCacheAccount()
    {
        lock (_sync) return _cacheAccountId;
    }

    private static string Key(Guid accountId) => accountId.ToString("D");

    private static string WeekKey(DateOnly weekStart) => weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Requiere <see cref="_sync"/>. true si <paramref name="accountId"/> es la vigente; liga la caché a ella.</summary>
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
    private void ResetLocked()
    {
        _sharedAchievements = null;
        _sharedVersion++;
        _feedItems = null;
        _feedNextCursor = null;
        _profiles.Clear();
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

    private IReadOnlySet<string>? GetCachedShared()
    {
        lock (_sync) return CacheBelongsToCurrentAccountLocked() && _sharedAchievements is not null
            ? _sharedAchievements.ToHashSet(StringComparer.Ordinal)
            : null;
    }

    private ActivityPage? GetCachedFeed()
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked() || _feedItems is null) return null;
            return new ActivityPage(_feedItems.ToArray(), _feedNextCursor, _feedRetrievedAtUtc) { IsFromCache = true };
        }
    }

    private FriendProfile? GetCachedProfile(Guid accountId)
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked()) return null;
            return _profiles.TryGetValue(accountId, out var profile) ? profile with { IsFromCache = true } : null;
        }
    }

    private void ForgetProfile(Guid? owner, Guid accountId)
    {
        lock (_sync)
        {
            if (owner is { } id && _cacheAccountId == id) _profiles.Remove(accountId);
        }
    }

    private void RemoveFromFeed(Guid owner, Guid postId, bool raise = true)
    {
        bool removed;
        lock (_sync)
        {
            removed = _cacheAccountId == owner && _feedItems is not null && _feedItems.RemoveAll(i => i.PostId == postId) > 0;
        }
        if (removed && raise) RaiseActivityChanged();
    }

    private static SharedPost? ToSharedPost(PostDto dto) => PostKinds.Parse(dto.Kind) is { } kind
        ? new SharedPost(dto.Id, kind, dto.AchievementId, dto.WeekStart, dto.GoalMinutes,
            SharingApiDates.AsUtc(dto.OccurredAtUtc), SharingApiDates.AsUtc(dto.CreatedAtUtc))
        : null;

    /// <summary>Null si el tipo es de una versión posterior de la API (se omite).</summary>
    private static ActivityItem? ToActivityItem(FeedItemDto dto) => PostKinds.Parse(dto.Kind) is { } kind
        ? new ActivityItem(dto.Id, kind, dto.AchievementId, dto.WeekStart, dto.GoalMinutes,
            SharingApiDates.AsUtc(dto.OccurredAtUtc), SharingApiDates.AsUtc(dto.CreatedAtUtc),
            dto.Author.AccountId, dto.Author.DisplayName, dto.IsOwn, ReactionSummary.From(dto.Reactions))
        : null;

    private static Func<string, CancellationToken, Task<bool>> NoContent(Func<string, CancellationToken, Task> call) =>
        async (token, ct) =>
        {
            await call(token, ct).ConfigureAwait(false);
            return true;
        };

    private SharingResult MapFailure<T>(AuthenticatedCallResult<T> call, string operation)
    {
        if (call.ApiError is { } error) return FromApiError(error, operation);
        if (call.IsAccountMismatch)
        {
            _logger.LogInformation("Operación social no enviada ({Operation}): la cuenta cambió.", operation);
            return SharingResult.Failure(SharingResultStatus.AccountChanged);
        }
        var status = call.SessionFailure switch
        {
            AccountResultStatus.NotSignedIn => SharingResultStatus.NotSignedIn,
            AccountResultStatus.SessionExpired => SharingResultStatus.SessionExpired,
            AccountResultStatus.StorageFailed => SharingResultStatus.StorageFailed,
            AccountResultStatus.NoNetwork => SharingResultStatus.NoNetwork,
            AccountResultStatus.ServerNotConfigured => SharingResultStatus.ServerNotConfigured,
            AccountResultStatus.TooManyRequests => SharingResultStatus.TooManyRequests,
            _ => SharingResultStatus.ServerUnavailable
        };
        _logger.LogInformation("Operación social sin sesión utilizable ({Operation}): {Session} → {Result}.",
            operation, call.SessionFailure, status);
        return SharingResult.Failure(status);
    }

    private SharingResult FromApiError(ApiException ex, string operation)
    {
        var result = ex.Kind switch
        {
            ApiErrorKind.NoNetwork => SharingResult.Failure(SharingResultStatus.NoNetwork),
            ApiErrorKind.ServerNotConfigured => SharingResult.Failure(SharingResultStatus.ServerNotConfigured),
            ApiErrorKind.TooManyRequests => new SharingResult { Status = SharingResultStatus.TooManyRequests, RetryAfter = ex.RetryAfter },
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.NotFound) => SharingResult.Failure(SharingResultStatus.NotFound),
            _ when ex.Is(ApiErrorKind.Validation, ApiErrorCodes.OwnPost) => SharingResult.Failure(SharingResultStatus.OwnPost),
            _ when ex.Is(ApiErrorKind.Validation, ApiErrorCodes.InvalidCursor) => SharingResult.Failure(SharingResultStatus.InvalidCursor),
            _ when ex.Is(ApiErrorKind.Validation, ApiErrorCodes.NotShared) => SharingResult.Failure(SharingResultStatus.NotShared),
            ApiErrorKind.Validation => SharingResult.Failure(SharingResultStatus.ValidationFailed),
            // 401/403/404 sin un code conocido (plataforma, proxy o servidor sin el endpoint), 5xx, tiempo agotado...
            _ => SharingResult.Failure(SharingResultStatus.ServerUnavailable)
        };
        _logger.LogInformation("Operación social fallida ({Operation}): {Kind} ({Status}, code {Code}) → {Result}.",
            operation, ex.Kind, ex.StatusCode, ex.Code, result.Status);
        return result;
    }

    private static SharingResult<T> AccountChanged<T>() => SharingResult<T>.From(SharingResult.Failure(SharingResultStatus.AccountChanged));

    private void RaiseSharingStateChanged() => Raise(SharingStateChanged, nameof(SharingStateChanged));

    private void RaiseActivityChanged() => Raise(ActivityChanged, nameof(ActivityChanged));

    private void Raise(EventHandler? handlers, string eventName)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Un suscriptor de {Event} falló.", eventName);
            }
        }
    }

    private static void ThrowIfEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador no puede estar vacío.", paramName);
    }
}
