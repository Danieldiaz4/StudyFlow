using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Singleton a propósito: conserva en memoria la caché de amistades y solicitudes, la lista de bloqueados, los ajustes de
/// privacidad y el código de invitación creado en esta ejecución. Nada de esto se guarda en SQLite, Preferences ni
/// SecureStorage.
/// <para>
/// Aislamiento entre cuentas: la caché va ligada a <see cref="_cacheAccountId"/>. <see cref="IAuthenticatedApiCaller.AccountChanged"/>
/// la vacía, y antes de aplicar cualquier respuesta se comprueba bajo <see cref="_sync"/> que la cuenta con la que se hizo
/// la llamada sigue siendo <see cref="IAuthenticatedApiCaller.CurrentAccountId"/>; si no, se descarta
/// (<see cref="FriendsResultStatus.AccountChanged"/>). Las lecturas de caché hacen la misma comprobación.
/// </para>
/// <para>
/// Concurrencia: <see cref="_sync"/> solo protege operaciones en memoria cortas, nunca una petición HTTP. Cada cambio
/// confirmado incrementa <see cref="_summaryVersion"/> o <see cref="_invitationVersion"/>; una consulta que empezó antes
/// de ese cambio no sobrescribe la caché con datos anteriores a él (el resumen se vuelve a pedir una vez).
/// </para>
/// </summary>
public sealed class FriendsService : IFriendsService, IDisposable
{
    /// <summary>Margen al comparar caducidades del servidor para reconocer la misma invitación.</summary>
    private static readonly TimeSpan SameInvitationTolerance = TimeSpan.FromSeconds(1);

    private readonly Conexion _api;
    private readonly IAuthenticatedApiCaller _account;
    private readonly TimeProvider _time;
    private readonly ILogger<FriendsService> _logger;
    private readonly Lock _sync = new();

    // Estado protegido por _sync. Invariante: si hay datos en caché, _cacheAccountId no es null.
    private Guid? _cacheAccountId;
    private FriendsSummary? _summary;
    private long _summaryVersion;
    private InvitationState? _invitation;
    private long _invitationVersion;
    private IReadOnlyList<BlockedAccountItem>? _blocked;
    private long _blockedVersion;
    private PrivacySettings? _privacy;
    private long _privacyVersion;
    private bool _disposed;

    public FriendsService(Conexion api, IAuthenticatedApiCaller account, TimeProvider time, ILogger<FriendsService> logger)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _api = api;
        _account = account;
        _time = time;
        _logger = logger;
        _account.AccountChanged += OnAccountChanged;
    }

    public event EventHandler<FriendRelationshipEndedEventArgs>? RelationshipEnded;

    public event EventHandler<PrivacySettingsChangedEventArgs>? PrivacyChanged;

    public async Task<FriendsResult<FriendsSummary>> GetSummaryAsync(bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && GetCachedSummary() is { } cached) return FriendsResult<FriendsSummary>.Ok(cached);

        for (var attempt = 0; ; attempt++)
        {
            long version;
            lock (_sync) version = _summaryVersion;

            var call = await _account.CallAuthenticatedAsync(FetchSummaryAsync, cancellationToken).ConfigureAwait(false);
            if (!call.IsSuccess)
                return FriendsResult<FriendsSummary>.From(MapFailure(call, "resumen"), GetCachedSummary());

            var (friends, requests) = call.Value;
            var fresh = Sorted(new FriendsSummary(friends.Friends, requests.Incoming, requests.Outgoing, _time.GetUtcNow()));
            lock (_sync)
            {
                if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<FriendsSummary>();
                if (_summaryVersion == version)
                {
                    _summary = fresh;
                    return FriendsResult<FriendsSummary>.Ok(fresh);
                }
            }
            // Un cambio confirmado llegó durante la consulta: puede que la respuesta no lo refleje.
            if (attempt > 0) return FriendsResult<FriendsSummary>.Ok(fresh);
            _logger.LogDebug("Las amistades cambiaron durante la consulta; se vuelve a pedir el resumen.");
        }
    }

    public async Task<FriendsResult<InvitationState>> GetInvitationAsync(CancellationToken cancellationToken = default)
    {
        long version;
        lock (_sync) version = _invitationVersion;

        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.GetCurrentInvitationAsync(token, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return FriendsResult<InvitationState>.From(MapFailure(call, "invitación"), GetCachedInvitation());

        var response = call.Value!;
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<InvitationState>();
            // Si entretanto se creó o revocó el código, el estado local es más reciente que esta respuesta.
            if (_invitationVersion == version) _invitation = Merge(_invitation, response);
            return FriendsResult<InvitationState>.Ok(Visible(_invitation ?? Merge(null, response)));
        }
    }

    public async Task<FriendsResult<InvitationState>> CreateInvitationAsync(CancellationToken cancellationToken = default)
    {
        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.CreateInvitationAsync(token, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return FriendsResult<InvitationState>.From(MapFailure(call, "crear invitación"));

        var created = new InvitationState(true, call.Value!.ExpiresAtUtc, call.Value.Code);
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<InvitationState>();
            _invitationVersion++;
            // Con dos creaciones simultáneas vale la última del servidor, que es la que caduca más tarde.
            if (_invitation is not { HasCode: true, ExpiresAtUtc: { } known } || known <= created.ExpiresAtUtc)
                _invitation = created;
            return FriendsResult<InvitationState>.Ok(_invitation);
        }
    }

    public async Task<FriendsResult> RevokeInvitationAsync(CancellationToken cancellationToken = default)
    {
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.RevokeCurrentInvitationAsync(token, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return MapFailure(call, "revocar invitación");

        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return FriendsResult.Failure(FriendsResultStatus.AccountChanged);
            _invitationVersion++;
            _invitation = InvitationState.Inactive;
            return FriendsResult.Ok();
        }
    }

    public async Task<FriendsResult<FriendRequestItem>> SendFriendRequestAsync(string code,
        CancellationToken cancellationToken = default)
    {
        var normalized = FriendRules.NormalizeInvitationCode(code);
        if (FriendRules.ValidateInvitationCode(normalized) is { } message)
            return FriendsResult<FriendRequestItem>.From(Invalid(FriendFields.Code, message));

        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.SendFriendRequestAsync(token, normalized, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return FriendsResult<FriendRequestItem>.From(MapFailure(call, "enviar solicitud"));

        var request = call.Value!;
        return TryUpdateSummary(call.AccountId, s => s with { Outgoing = s.Outgoing.Where(r => r.Id != request.Id).Append(request).ToArray() })
            ? FriendsResult<FriendRequestItem>.Ok(request)
            : AccountChanged<FriendRequestItem>();
    }

    public async Task<FriendsResult<FriendItem>> AcceptFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(requestId, nameof(requestId));
        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.AcceptFriendRequestAsync(token, requestId, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess)
            return FriendsResult<FriendItem>.From(ForgetIfNotFound(MapFailure(call, "aceptar solicitud"), call.AccountId, requestId));

        var friend = call.Value!;
        return TryUpdateSummary(call.AccountId, s => s with
            {
                Friends = s.Friends.Where(f => f.AccountId != friend.AccountId).Append(friend).ToArray(),
                // Ya son amigos: cualquier otra solicitud pendiente entre las dos cuentas deja de tener sentido.
                Incoming = s.Incoming.Where(r => r.Id != requestId && r.AccountId != friend.AccountId).ToArray(),
                Outgoing = s.Outgoing.Where(r => r.AccountId != friend.AccountId).ToArray()
            })
            ? FriendsResult<FriendItem>.Ok(friend)
            : AccountChanged<FriendItem>();
    }

    public async Task<FriendsResult> RejectFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(requestId, nameof(requestId));
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.RejectFriendRequestAsync(token, requestId, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return ForgetIfNotFound(MapFailure(call, "rechazar solicitud"), call.AccountId, requestId);
        return TryUpdateSummary(call.AccountId, s => WithoutRequest(s, requestId))
            ? FriendsResult.Ok()
            : FriendsResult.Failure(FriendsResultStatus.AccountChanged);
    }

    public async Task<FriendsResult> CancelFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(requestId, nameof(requestId));
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.CancelFriendRequestAsync(token, requestId, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return ForgetIfNotFound(MapFailure(call, "cancelar solicitud"), call.AccountId, requestId);
        return TryUpdateSummary(call.AccountId, s => WithoutRequest(s, requestId))
            ? FriendsResult.Ok()
            : FriendsResult.Failure(FriendsResultStatus.AccountChanged);
    }

    public async Task<FriendsResult> RemoveFriendAsync(Guid friendAccountId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(friendAccountId, nameof(friendAccountId));
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.RemoveFriendAsync(token, friendAccountId, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return MapFailure(call, "eliminar amistad");
        if (!TryUpdateSummary(call.AccountId, s => s with { Friends = s.Friends.Where(f => f.AccountId != friendAccountId).ToArray() }))
            return FriendsResult.Failure(FriendsResultStatus.AccountChanged);
        RaiseRelationshipEnded(call.AccountId!.Value, friendAccountId, blocked: false);
        return FriendsResult.Ok();
    }

    public async Task<FriendsResult<IReadOnlyList<BlockedAccountItem>>> GetBlockedAsync(CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            long version;
            lock (_sync) version = _blockedVersion;

            var call = await _account.CallAuthenticatedAsync(
                (token, ct) => _api.GetBlockedAccountsAsync(token, ct), cancellationToken).ConfigureAwait(false);
            if (!call.IsSuccess)
                return FriendsResult<IReadOnlyList<BlockedAccountItem>>.From(MapFailure(call, "bloqueados"), GetCached(() => _blocked));

            var fresh = SortedBlocked(call.Value!.Blocked);
            lock (_sync)
            {
                if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<IReadOnlyList<BlockedAccountItem>>();
                if (_blockedVersion == version)
                {
                    _blocked = fresh;
                    return FriendsResult<IReadOnlyList<BlockedAccountItem>>.Ok(fresh);
                }
            }
            // Se bloqueó o desbloqueó a alguien durante la consulta: puede que la respuesta no lo refleje.
            if (attempt > 0) return FriendsResult<IReadOnlyList<BlockedAccountItem>>.Ok(fresh);
            _logger.LogDebug("Los bloqueos cambiaron durante la consulta; se vuelve a pedir la lista.");
        }
    }

    public async Task<FriendsResult<BlockedAccountItem>> BlockAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(accountId, nameof(accountId));
        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.BlockAccountAsync(token, accountId, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess)
        {
            var failure = MapFailure(call, "bloquear");
            // Ya no hay relación en el servidor: lo que quede de esa cuenta en la caché está desfasado.
            if (failure.Status == FriendsResultStatus.AccountNotFound)
            {
                if (!TryUpdateSummary(call.AccountId, s => WithoutAccount(s, accountId))) return AccountChanged<BlockedAccountItem>();
                RaiseRelationshipEnded(call.AccountId!.Value, accountId, blocked: true);
            }
            return FriendsResult<BlockedAccountItem>.From(failure);
        }

        var block = call.Value!;
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<BlockedAccountItem>();
            _summaryVersion++;
            if (_summary is not null) _summary = Sorted(WithoutAccount(_summary, accountId));
            _blockedVersion++;
            if (_blocked is not null)
                _blocked = SortedBlocked(_blocked.Where(b => b.AccountId != block.AccountId).Append(block));
        }
        RaiseRelationshipEnded(call.AccountId!.Value, accountId, blocked: true);
        return FriendsResult<BlockedAccountItem>.Ok(block);
    }

    public async Task<FriendsResult> UnblockAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(accountId, nameof(accountId));
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.UnblockAccountAsync(token, accountId, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return MapFailure(call, "desbloquear");

        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return FriendsResult.Failure(FriendsResultStatus.AccountChanged);
            _blockedVersion++;
            if (_blocked is not null) _blocked = _blocked.Where(b => b.AccountId != accountId).ToArray();
            return FriendsResult.Ok();
        }
    }

    public async Task<FriendsResult> ReportAsync(Guid accountId, ReportReason reason, string? comment,
        CancellationToken cancellationToken = default)
    {
        ThrowIfEmpty(accountId, nameof(accountId));
        var apiReason = ReportRules.ToApiValue(reason);
        var normalized = ReportRules.NormalizeComment(comment);
        if (ReportRules.ValidateComment(reason, normalized) is { } message) return Invalid(FriendFields.Comment, message);

        var request = new CreateReportRequest(accountId, apiReason, normalized);
        var call = await _account.CallAuthenticatedAsync(
            NoContent((token, ct) => _api.ReportAccountAsync(token, request, ct)), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return MapFailure(call, "reportar");
        lock (_sync)
        {
            return EnsureCurrentAccountLocked(call.AccountId)
                ? FriendsResult.Ok()
                : FriendsResult.Failure(FriendsResultStatus.AccountChanged);
        }
    }

    public async Task<FriendsResult<PrivacySettings>> GetPrivacyAsync(CancellationToken cancellationToken = default)
    {
        long version;
        lock (_sync) version = _privacyVersion;

        var call = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.GetPrivacyAsync(token, ct), cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return FriendsResult<PrivacySettings>.From(MapFailure(call, "privacidad"), GetCached(() => _privacy));

        var fresh = ToSettings(call.Value!);
        PrivacySettings current;
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<PrivacySettings>();
            // Si entretanto se cambió el ajuste, vale el confirmado por ese cambio.
            if (_privacyVersion == version || _privacy is null) _privacy = fresh;
            current = _privacy;
        }
        RaisePrivacyChanged(call.AccountId!.Value, current);
        return FriendsResult<PrivacySettings>.Ok(current);
    }

    public Task<FriendsResult<PrivacySettings>> SetAcceptsFriendRequestsAsync(bool acceptsFriendRequests,
        CancellationToken cancellationToken = default) =>
        UpdatePrivacyAsync(new UpdatePrivacyRequest(acceptsFriendRequests), "cambiar privacidad", cancellationToken);

    public async Task<FriendsResult<PrivacySettings>> SetAutoShareAsync(bool? autoShareAchievements, bool? autoShareWeeklyGoals,
        CancellationToken cancellationToken = default)
    {
        if (autoShareAchievements is null && autoShareWeeklyGoals is null)
            throw new ArgumentException("Indica al menos un ajuste de compartir automático.", nameof(autoShareAchievements));

        // El PUT exige «Aceptar solicitudes»: se lee siempre del servidor justo antes (no de la caché, que puede no
        // reflejar un cambio hecho en otro dispositivo) y el PUT sale con la misma cuenta que la lectura.
        var read = await _account.CallAuthenticatedAsync(
            (token, ct) => _api.GetPrivacyAsync(token, ct), cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess) return FriendsResult<PrivacySettings>.From(MapFailure(read, "privacidad"));
        var accepts = ToSettings(read.Value!).AcceptsFriendRequests;
        return await UpdatePrivacyAsync(
            new UpdatePrivacyRequest(accepts, autoShareAchievements, autoShareWeeklyGoals),
            "cambiar compartir automático", cancellationToken, read.AccountId).ConfigureAwait(false);
    }

    private async Task<FriendsResult<PrivacySettings>> UpdatePrivacyAsync(UpdatePrivacyRequest request, string operation,
        CancellationToken cancellationToken, Guid? expectedAccountId = null)
    {
        Func<string, CancellationToken, Task<PrivacySettingsResponse>> put = (token, ct) => _api.UpdatePrivacyAsync(token, request, ct);
        var call = expectedAccountId is { } expected
            ? await _account.CallAuthenticatedAsync(expected, put, cancellationToken).ConfigureAwait(false)
            : await _account.CallAuthenticatedAsync(put, cancellationToken).ConfigureAwait(false);
        if (!call.IsSuccess) return FriendsResult<PrivacySettings>.From(MapFailure(call, operation));

        var confirmed = ToSettings(call.Value!);
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(call.AccountId)) return AccountChanged<PrivacySettings>();
            _privacyVersion++;
            _privacy = confirmed;
        }
        RaisePrivacyChanged(call.AccountId!.Value, confirmed);
        return FriendsResult<PrivacySettings>.Ok(confirmed);
    }

    private static PrivacySettings ToSettings(PrivacySettingsResponse response) => new(
        response.AcceptsFriendRequests!.Value, response.AutoShareAchievements ?? false, response.AutoShareWeeklyGoals ?? false);

    private void RaiseRelationshipEnded(Guid ownerAccountId, Guid accountId, bool blocked) =>
        Raise(RelationshipEnded, new FriendRelationshipEndedEventArgs(ownerAccountId, accountId, blocked), nameof(RelationshipEnded));

    private void RaisePrivacyChanged(Guid accountId, PrivacySettings settings) =>
        Raise(PrivacyChanged, new PrivacySettingsChangedEventArgs(accountId, settings), nameof(PrivacyChanged));

    /// <summary>Avisa a cada suscriptor por separado (fuera de <see cref="_sync"/>): uno que falla no corta a los demás.</summary>
    private void Raise<TArgs>(EventHandler<TArgs>? handlers, TArgs args, string eventName)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<TArgs>>())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Un suscriptor de {Event} falló.", eventName);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            ResetLocked();
            _cacheAccountId = null;
        }
        _account.AccountChanged -= OnAccountChanged;
    }

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        lock (_sync)
        {
            ResetLocked();
            _cacheAccountId = null;
        }
        _logger.LogDebug("La cuenta cambió; se vacía la caché de amistades.");
    }

    /// <summary>Las dos consultas en paralelo. Si alguna recibe el 401 <c>unauthorized</c>, se propaga ese para renovar el token.</summary>
    private async Task<(FriendsResponse Friends, FriendRequestsResponse Requests)> FetchSummaryAsync(string token,
        CancellationToken cancellationToken)
    {
        var friendsTask = _api.GetFriendsAsync(token, cancellationToken);
        var requestsTask = _api.GetFriendRequestsAsync(token, cancellationToken);
        try
        {
            await Task.WhenAll(friendsTask, requestsTask).ConfigureAwait(false);
        }
        catch (ApiException) when (FindUnauthorized(friendsTask, requestsTask) is { } unauthorized)
        {
            ExceptionDispatchInfo.Throw(unauthorized);
        }
        return (await friendsTask.ConfigureAwait(false), await requestsTask.ConfigureAwait(false));
    }

    private static ApiException? FindUnauthorized(params Task[] tasks) =>
        tasks.Where(t => t.IsFaulted)
            .SelectMany(t => t.Exception!.InnerExceptions)
            .OfType<ApiException>()
            .FirstOrDefault(e => e.IsRejectedWith(ApiErrorCodes.Unauthorized));

    private static Func<string, CancellationToken, Task<bool>> NoContent(Func<string, CancellationToken, Task> call) =>
        async (token, ct) =>
        {
            await call(token, ct).ConfigureAwait(false);
            return true;
        };

    /// <summary>
    /// Requiere <see cref="_sync"/>. true si <paramref name="accountId"/> es la cuenta vigente; entonces la caché queda
    /// ligada a ella (si era de otra cuenta, se vacía antes).
    /// </summary>
    private bool EnsureCurrentAccountLocked(Guid? accountId)
    {
        if (accountId is not { } id || _disposed || _account.CurrentAccountId != id) return false;
        if (_cacheAccountId != id)
        {
            // Si había otra cuenta, se descarta lo suyo; si no había ninguna, la caché ya está vacía.
            if (_cacheAccountId is not null) ResetLocked();
            _cacheAccountId = id;
        }
        return true;
    }

    /// <summary>Requiere <see cref="_sync"/>.</summary>
    private void ResetLocked()
    {
        _summary = null;
        _invitation = null;
        _blocked = null;
        _privacy = null;
        _summaryVersion++;
        _invitationVersion++;
        _blockedVersion++;
        _privacyVersion++;
    }

    /// <summary>Valor en memoria (leído bajo <see cref="_sync"/>) si la caché es de la cuenta vigente.</summary>
    private T? GetCached<T>(Func<T?> read) where T : class
    {
        lock (_sync) return CacheBelongsToCurrentAccountLocked() ? read() : null;
    }

    /// <summary>Caché del resumen si es de la cuenta vigente; si es de otra, la descarta.</summary>
    private FriendsSummary? GetCachedSummary()
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked()) return null;
            return _summary is null ? null : _summary with { IsFromCache = true };
        }
    }

    private InvitationState? GetCachedInvitation()
    {
        lock (_sync)
        {
            if (!CacheBelongsToCurrentAccountLocked()) return null;
            return _invitation is null ? null : Visible(_invitation);
        }
    }

    /// <summary>Requiere <see cref="_sync"/>.</summary>
    private bool CacheBelongsToCurrentAccountLocked()
    {
        if (_cacheAccountId is null) return false;
        if (_cacheAccountId == _account.CurrentAccountId) return true;
        ResetLocked();
        _cacheAccountId = null;
        return false;
    }

    /// <summary>Aplica un cambio confirmado. false si la cuenta ya no es la vigente (no se toca nada).</summary>
    private bool TryUpdateSummary(Guid? accountId, Func<FriendsSummary, FriendsSummary> update)
    {
        lock (_sync)
        {
            if (!EnsureCurrentAccountLocked(accountId)) return false;
            // Aunque no haya resumen en caché: invalida una consulta en curso que no reflejaría el cambio.
            _summaryVersion++;
            if (_summary is not null) _summary = Sorted(update(_summary));
            return true;
        }
    }

    /// <summary>Con <see cref="FriendsResultStatus.RequestNotFound"/> quita la solicitud de la caché.</summary>
    private FriendsResult ForgetIfNotFound(FriendsResult failure, Guid? accountId, Guid requestId)
    {
        if (failure.Status != FriendsResultStatus.RequestNotFound) return failure;
        return TryUpdateSummary(accountId, s => WithoutRequest(s, requestId))
            ? failure
            : FriendsResult.Failure(FriendsResultStatus.AccountChanged);
    }

    private static FriendsSummary WithoutRequest(FriendsSummary summary, Guid requestId) => summary with
    {
        Incoming = summary.Incoming.Where(r => r.Id != requestId).ToArray(),
        Outgoing = summary.Outgoing.Where(r => r.Id != requestId).ToArray()
    };

    /// <summary>Sin la amistad ni las solicitudes (en cualquier sentido) de esa cuenta.</summary>
    private static FriendsSummary WithoutAccount(FriendsSummary summary, Guid accountId) => summary with
    {
        Friends = summary.Friends.Where(f => f.AccountId != accountId).ToArray(),
        Incoming = summary.Incoming.Where(r => r.AccountId != accountId).ToArray(),
        Outgoing = summary.Outgoing.Where(r => r.AccountId != accountId).ToArray()
    };

    private static BlockedAccountItem[] SortedBlocked(IEnumerable<BlockedAccountItem> blocked) =>
        blocked.OrderByDescending(b => b.BlockedAtUtc).ThenBy(b => b.AccountId).ToArray();

    private static FriendsSummary Sorted(FriendsSummary summary) => summary with
    {
        Friends = summary.Friends.OrderBy(f => f.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.AccountId).ToArray(),
        Incoming = summary.Incoming.OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id).ToArray(),
        Outgoing = summary.Outgoing.OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id).ToArray(),
        IsFromCache = false
    };

    /// <summary>Conserva el código conocido solo si el servidor sigue teniendo esa misma invitación activa.</summary>
    private static InvitationState Merge(InvitationState? known, InvitationStatusResponse response)
    {
        if (!response.Active) return InvitationState.Inactive;
        if (known is { HasCode: true, ExpiresAtUtc: { } knownExpiry } && response.ExpiresAtUtc is { } expiry &&
            (knownExpiry - expiry).Duration() <= SameInvitationTolerance)
            return known;
        return new InvitationState(true, response.ExpiresAtUtc, null);
    }

    /// <summary>Una invitación caducada según el reloj del dispositivo se muestra como inactiva.</summary>
    private InvitationState Visible(InvitationState state) =>
        state.IsActive && state.ExpiresAtUtc is { } expires && expires <= _time.GetUtcNow() ? InvitationState.Inactive : state;

    private FriendsResult MapFailure<T>(AuthenticatedCallResult<T> call, string operation)
    {
        if (call.ApiError is { } error) return FromApiError(error, operation);
        if (call.IsAccountMismatch) return FriendsResult.Failure(FriendsResultStatus.AccountChanged);
        var status = call.SessionFailure switch
        {
            AccountResultStatus.NotSignedIn => FriendsResultStatus.NotSignedIn,
            AccountResultStatus.SessionExpired => FriendsResultStatus.SessionExpired,
            AccountResultStatus.StorageFailed => FriendsResultStatus.StorageFailed,
            AccountResultStatus.NoNetwork => FriendsResultStatus.NoNetwork,
            AccountResultStatus.ServerNotConfigured => FriendsResultStatus.ServerNotConfigured,
            AccountResultStatus.TooManyRequests => FriendsResultStatus.TooManyRequests,
            _ => FriendsResultStatus.ServerUnavailable
        };
        _logger.LogInformation("Operación de amistades sin sesión utilizable ({Operation}): {Session} → {Result}.",
            operation, call.SessionFailure, status);
        return FriendsResult.Failure(status);
    }

    private FriendsResult FromApiError(ApiException ex, string operation)
    {
        var result = ex.Kind switch
        {
            ApiErrorKind.NoNetwork => FriendsResult.Failure(FriendsResultStatus.NoNetwork),
            ApiErrorKind.ServerNotConfigured => FriendsResult.Failure(FriendsResultStatus.ServerNotConfigured),
            ApiErrorKind.TooManyRequests => new FriendsResult { Status = FriendsResultStatus.TooManyRequests, RetryAfter = ex.RetryAfter },
            ApiErrorKind.Validation => new FriendsResult
            {
                Status = FriendsResultStatus.ValidationFailed, FieldErrors = NormalizeFieldErrors(ex.FieldErrors)
            },
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.InvitationInvalid) => FriendsResult.Failure(FriendsResultStatus.InvitationInvalid),
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.RequestNotFound) => FriendsResult.Failure(FriendsResultStatus.RequestNotFound),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.OwnInvitation) => FriendsResult.Failure(FriendsResultStatus.OwnInvitation),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.AlreadyFriends) => FriendsResult.Failure(FriendsResultStatus.AlreadyFriends),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.RequestAlreadyPending) => FriendsResult.Failure(FriendsResultStatus.RequestAlreadyPending),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.FriendLimitReached) => FriendsResult.Failure(FriendsResultStatus.FriendLimitReached),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.RequestLimitReached) => FriendsResult.Failure(FriendsResultStatus.RequestLimitReached),
            _ when ex.Is(ApiErrorKind.NotFound, ApiErrorCodes.AccountNotFound) => FriendsResult.Failure(FriendsResultStatus.AccountNotFound),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.BlockedByAccount) => FriendsResult.Failure(FriendsResultStatus.BlockedByAccount),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.AccountBlocked) => FriendsResult.Failure(FriendsResultStatus.AccountBlocked),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.RequestsClosed) => FriendsResult.Failure(FriendsResultStatus.RequestsClosed),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.BlockLimitReached) => FriendsResult.Failure(FriendsResultStatus.BlockLimitReached),
            _ when ex.Is(ApiErrorKind.Conflict, ApiErrorCodes.ReportLimitReached) => FriendsResult.Failure(FriendsResultStatus.ReportLimitReached),
            // 401/403/404 sin un code conocido (plataforma, proxy o servidor sin el endpoint), 5xx, tiempo agotado...
            _ => FriendsResult.Failure(FriendsResultStatus.ServerUnavailable)
        };
        _logger.LogInformation("Operación de amistades fallida ({Operation}): {Kind} ({Status}, code {Code}) → {Result}.",
            operation, ex.Kind, ex.StatusCode, ex.Code, result.Status);
        return result;
    }

    private static readonly string[] KnownFields = [FriendFields.Code, FriendFields.Reason, FriendFields.Comment];

    /// <summary>Lleva las claves del servidor («Code», «$.comment», «request.Reason»…) a <see cref="FriendFields"/>.</summary>
    private static Dictionary<string, IReadOnlyList<string>> NormalizeFieldErrors(IReadOnlyDictionary<string, string[]> errors)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, messages) in errors)
        {
            var name = key[(key.LastIndexOf('.') + 1)..];
            var field = KnownFields.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase)) ?? key;
            result[field] = result.TryGetValue(field, out var existing) ? (string[])[.. existing, .. messages] : messages;
        }
        return result;
    }

    private static FriendsResult Invalid(string field, string message) => new()
    {
        Status = FriendsResultStatus.ValidationFailed,
        FieldErrors = new Dictionary<string, IReadOnlyList<string>> { [field] = new[] { message } }
    };

    private static FriendsResult<T> AccountChanged<T>() => FriendsResult<T>.From(FriendsResult.Failure(FriendsResultStatus.AccountChanged));

    private static void ThrowIfEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador no puede estar vacío.", paramName);
    }
}
