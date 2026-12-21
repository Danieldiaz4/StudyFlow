using System.Text.Json;
using StudyFlow.Data;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>
/// Sustituye a <see cref="IAuthenticatedApiCaller"/> en los tests de amistades: sin almacén ni renovación. La cuenta
/// vigente se fija a mano y todas las llamadas usan <see cref="AccessToken"/>. Como AccountService, cada llamada toma la
/// cuenta vigente al empezar: una respuesta que llega tras <see cref="SwitchAccount"/> se atribuye a la cuenta antigua.
/// </summary>
public sealed class FakeAuthenticatedApiCaller : IAuthenticatedApiCaller
{
    public const string AccessToken = "access-fijo";

    private readonly Lock _sync = new();
    private Guid? _currentAccountId;
    private int _callCount;

    public FakeAuthenticatedApiCaller(Guid? accountId = null)
    {
        _currentAccountId = accountId;
    }

    public Guid? CurrentAccountId
    {
        get
        {
            lock (_sync) return _currentAccountId;
        }
    }

    public event EventHandler? AccountChanged;

    /// <summary>Llamadas recibidas, también las que fallan por sesión.</summary>
    public int CallCount
    {
        get
        {
            lock (_sync) return _callCount;
        }
    }

    /// <summary>Número de suscriptores actuales de <see cref="AccountChanged"/>.</summary>
    public int Subscribers => AccountChanged?.GetInvocationList().Length ?? 0;

    /// <summary>Si tiene valor, cada llamada falla con ese estado sin ejecutar la petición.</summary>
    public AccountResultStatus? SessionFailure { get; set; }

    /// <summary>Cambia la cuenta vigente sin avisar (una caché que todavía no ha recibido el evento).</summary>
    public void SetCurrentAccountSilently(Guid? accountId)
    {
        lock (_sync) _currentAccountId = accountId;
    }

    /// <summary>Cambia la cuenta vigente y avisa, como al entrar con otra cuenta o al cerrar sesión.</summary>
    /// <param name="reason">Si no es null, el aviso lleva el motivo (<see cref="AccountChangedEventArgs"/>), como el de AccountService.</param>
    public void SwitchAccount(Guid? accountId, AccountChangeReason? reason = null)
    {
        SetCurrentAccountSilently(accountId);
        RaiseAccountChanged(reason);
    }

    /// <summary>Avisa de un cambio de cuenta; con <paramref name="reason"/> el aviso lleva el motivo.</summary>
    public void RaiseAccountChanged(AccountChangeReason? reason = null) =>
        AccountChanged?.Invoke(this, reason is { } r ? new AccountChangedEventArgs(r) : EventArgs.Empty);

    /// <summary>Llamadas con cuenta esperada que no se ejecutaron porque la vigente era otra.</summary>
    public int MismatchCount
    {
        get
        {
            lock (_sync) return _mismatchCount;
        }
    }

    private int _mismatchCount;

    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default) => CallCoreAsync(null, call, cancellationToken);

    /// <summary>Como AccountService: si la cuenta vigente no es <paramref name="expectedAccountId"/>, falla sin llamar.</summary>
    public Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Guid expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken = default) =>
        CallCoreAsync(expectedAccountId, call, cancellationToken);

    private async Task<AuthenticatedCallResult<T>> CallCoreAsync<T>(Guid? expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        Guid? account;
        lock (_sync)
        {
            _callCount++;
            account = _currentAccountId;
        }
        if (SessionFailure is { } failure) return AuthenticatedCallResult<T>.FromSessionFailure(failure, account);
        if (account is not { } accountId) return AuthenticatedCallResult<T>.FromSessionFailure(AccountResultStatus.NotSignedIn);
        if (expectedAccountId is { } expected && expected != accountId)
        {
            lock (_sync) _mismatchCount++;
            return AuthenticatedCallResult<T>.FromAccountMismatch(accountId);
        }
        try
        {
            var value = await call(AccessToken, cancellationToken).ConfigureAwait(false);
            return AuthenticatedCallResult<T>.Success(accountId, value);
        }
        catch (ApiException ex)
        {
            return AuthenticatedCallResult<T>.FromApiError(accountId, ex);
        }
    }
}

/// <summary>Datos de prueba de amistades: fechas fijas, identificadores de solicitud y JSON con el contrato de la API.</summary>
public static class FriendsTestData
{
    /// <summary>Hora del reloj de prueba de FriendsService.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 13, 9, 0, 0, TimeSpan.Zero);
    /// <summary>Caducidad anterior a <see cref="Expires"/>, para simular un código distinto.</summary>
    public static readonly DateTimeOffset EarlierExpiry = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    /// <summary>Caducidad de una invitación creada en <see cref="Now"/>.</summary>
    public static readonly DateTimeOffset Expires = new(2026, 11, 13, 11, 0, 0, TimeSpan.Zero);

    public static readonly Guid Dani = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid RequestFromCarla = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid SecondRequestFromCarla = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public static readonly Guid RequestFromBea = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    public static readonly Guid RequestToCarla = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");
    public static readonly Guid RequestToBea = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005");
    public static readonly Guid NewRequest = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000006");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Una solicitud (<c>FriendRequestItem</c>).</summary>
    public static string Request(Guid id, Guid accountId, string displayName, DateTimeOffset createdAtUtc) =>
        Json(new Dictionary<string, object?>
        {
            ["id"] = id, ["accountId"] = accountId, ["displayName"] = displayName, ["createdAtUtc"] = createdAtUtc
        });

    /// <summary>Una amistad (<c>FriendItem</c>).</summary>
    public static string Friend(Guid accountId, string displayName) =>
        Json(new Dictionary<string, object?> { ["accountId"] = accountId, ["displayName"] = displayName, ["sinceUtc"] = Now });

    /// <summary>Cuerpo de <c>GET /friends</c>.</summary>
    public static string Friends(params string[] friends) => "{\"friends\":[" + string.Join(",", friends) + "]}";

    /// <summary>Cuerpo de <c>GET /friend-requests</c>.</summary>
    public static string Requests(string[] incoming, string[] outgoing) =>
        "{\"incoming\":[" + string.Join(",", incoming) + "],\"outgoing\":[" + string.Join(",", outgoing) + "]}";

    /// <summary>Cuerpo de <c>POST /invitations</c>.</summary>
    public static string Invitation(string code, DateTimeOffset expiresAtUtc) =>
        Json(new Dictionary<string, object?> { ["code"] = code, ["expiresAtUtc"] = expiresAtUtc });

    /// <summary>Cuerpo de <c>GET /invitations/current</c>.</summary>
    public static string InvitationStatus(bool active, DateTimeOffset? expiresAtUtc) =>
        Json(new Dictionary<string, object?> { ["active"] = active, ["expiresAtUtc"] = expiresAtUtc });

    private static string Json(Dictionary<string, object?> value) => JsonSerializer.Serialize(value, Options);
}
