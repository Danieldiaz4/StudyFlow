using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class AccountServiceTests
{
    private const string Password = "Clave-Secreta-2026";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly AccountService _service;

    public AccountServiceTests()
    {
        _service = new AccountService(CreateApi(Server), _store, _time, NullLogger<AccountService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion CreateApi(Uri? server) =>
        new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, server);

    /// <summary>Peticiones a <c>/api/v1/auth/logout</c>; hay que esperar a <see cref="AccountService.WhenBackgroundIdleAsync"/> antes.</summary>
    private IReadOnlyList<FakeApiHandler.ApiCall> LogoutCalls => _handler.CallsTo("auth/logout");

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Sesión guardada de una cuenta; por defecto caduca dentro de 15 minutos.</summary>
    private static AccountSession Session(Guid accountId, string refreshToken = "refresh-old", string accessToken = "access-old",
        DateTimeOffset? expiresAtUtc = null) =>
        new(accountId, "ana@studyflow.test", "Ana", accessToken, expiresAtUtc ?? Now.AddMinutes(15), refreshToken);

    // ---------- Alta ----------

    [Fact]
    public async Task RegisterAsync_NewDevice_SavesSessionAndLinksAccount()
    {
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson());

        var result = await _service.RegisterAsync("ana@studyflow.test", Password, "Ana", cancellationToken: Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal(Ana, result.Account!.AccountId);
        Assert.Equal("refresh-1", _store.Session!.RefreshToken);
        Assert.Equal(Ana, _store.LastLinked);
        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/auth/register", call.Path);
        Assert.Contains("\"displayName\":\"Ana\"", call.Body);
    }

    [Fact]
    public async Task RegisterAsync_DeviceLinkedToAnotherAccount_ReturnsSwitchRequiredWithoutHttpCall()
    {
        _store.LastLinked = Bea;

        var result = await _service.RegisterAsync("ana@studyflow.test", Password, "Ana", cancellationToken: Ct);

        Assert.Equal(AccountResultStatus.AccountSwitchRequired, result.Status);
        Assert.Empty(_handler.Calls);
        Assert.Null(_store.Session);
        Assert.Equal(Bea, _store.LastLinked);
    }

    [Fact]
    public async Task RegisterAsync_ConfirmedSwitch_CallsServerLinksNewAccountAndRevokesPrevious()
    {
        _store.LastLinked = Bea;
        _store.Session = Session(Bea, refreshToken: "refresh-old");
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-new"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        var result = await _service.RegisterAsync("ana@studyflow.test", Password, "Ana", confirmAccountSwitch: true, cancellationToken: Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal(Ana, _store.LastLinked);
        Assert.Equal("refresh-new", _store.Session!.RefreshToken);
        Assert.Equal(2, _handler.Calls.Count);
        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-old", revoke.Body);
    }

    [Fact]
    public async Task RegisterAsync_ServerFieldErrors_MapsKeysToAccountFields()
    {
        _handler.ReplyProblem(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationFailed,
            errors: new Dictionary<string, string[]>
            {
                ["request.Email"] = ["Correo en uso en el servidor."],
                ["$.displayName"] = ["Nombre no admitido."]
            });

        var result = await _service.RegisterAsync("ana@studyflow.test", Password, "Ana", cancellationToken: Ct);

        Assert.Equal(AccountResultStatus.ValidationFailed, result.Status);
        Assert.Equal(["Correo en uso en el servidor."], result.FieldErrors[AccountFields.Email]);
        Assert.Equal(["Nombre no admitido."], result.FieldErrors[AccountFields.DisplayName]);
    }

    // ---------- Acceso ----------

    [Fact]
    public async Task LoginAsync_SameAccountAsLastLinked_SavesWithoutConfirmation()
    {
        _store.LastLinked = Ana;
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson());

        var result = await _service.LoginAsync("ana@studyflow.test", Password, Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Null(result.PendingSwitch);
        Assert.Equal("refresh-1", _store.Session!.RefreshToken);
        Assert.DoesNotContain(Password, result.ToString());
        Assert.DoesNotContain("refresh-1", result.ToString());
    }

    [Fact]
    public async Task LoginAsync_DifferentAccount_ReturnsPendingWithoutSaving()
    {
        _store.LastLinked = Bea;
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson());

        var result = await _service.LoginAsync("ana@studyflow.test", Password, Ct);

        Assert.Equal(AccountResultStatus.AccountSwitchRequired, result.Status);
        Assert.Equal(Ana, result.PendingSwitch!.Account.AccountId);
        Assert.Null(_store.Session);
        Assert.Equal(Bea, _store.LastLinked);
        Assert.Single(_handler.Calls);
    }

    [Fact]
    public async Task ConfirmAccountSwitchAsync_Pending_SavesSessionLinksAndRevokesPrevious()
    {
        _store.LastLinked = Bea;
        _store.Session = Session(Bea, refreshToken: "refresh-old");
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-ana"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);
        var pending = (await _service.LoginAsync("ana@studyflow.test", Password, Ct)).PendingSwitch!;

        var result = await _service.ConfirmAccountSwitchAsync(pending, Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal(Ana, _store.LastLinked);
        Assert.Equal(Ana, _store.Session!.AccountId);
        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-old", revoke.Body);
    }

    [Fact]
    public async Task ConfirmAccountSwitchAsync_AfterLifetime_ReturnsExpiredAndRevokes()
    {
        _store.LastLinked = Bea;
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-ana"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);
        var pending = (await _service.LoginAsync("ana@studyflow.test", Password, Ct)).PendingSwitch!;
        _time.Advance(AccountService.PendingSwitchLifetime);

        var result = await _service.ConfirmAccountSwitchAsync(pending, Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.AccountSwitchExpired, result.Status);
        Assert.Null(_store.Session);
        Assert.Equal(Bea, _store.LastLinked);
        Assert.Equal(2, _handler.Calls.Count);
        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-ana", revoke.Body);
    }

    [Fact]
    public async Task CancelAccountSwitchAsync_RevokesPendingWithoutSaving()
    {
        _store.LastLinked = Bea;
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-ana"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);
        var pending = (await _service.LoginAsync("ana@studyflow.test", Password, Ct)).PendingSwitch!;

        await _service.CancelAccountSwitchAsync(pending);
        await _service.WhenBackgroundIdleAsync();

        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-ana", revoke.Body);
        Assert.Null(_store.Session);
        Assert.Equal(Bea, _store.LastLinked);
        Assert.Equal(AccountResultStatus.AccountSwitchExpired, (await _service.ConfirmAccountSwitchAsync(pending, Ct)).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ApiErrorCodes.LockedOut, AccountResultStatus.LockedOut)]
    [InlineData(HttpStatusCode.Unauthorized, ApiErrorCodes.InvalidCredentials, AccountResultStatus.InvalidCredentials)]
    [InlineData(HttpStatusCode.Unauthorized, null, AccountResultStatus.ServerUnavailable)]
    [InlineData(HttpStatusCode.Forbidden, null, AccountResultStatus.ServerUnavailable)]
    public async Task LoginAsync_ServerRejects_MapsToAccountResultStatus(HttpStatusCode status, string? code,
        AccountResultStatus expected)
    {
        _handler.ReplyProblem(status, code);

        var result = await _service.LoginAsync("ana@studyflow.test", Password, Ct);

        Assert.Equal(expected, result.Status);
        Assert.Null(_store.Session);
    }

    [Fact]
    public async Task LoginAsync_StorageFails_ReturnsStorageFailedAndRevokesNewSession()
    {
        _store.SaveSucceeds = false;
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-ana"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        var result = await _service.LoginAsync("ana@studyflow.test", Password, Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.StorageFailed, result.Status);
        Assert.Equal(2, _handler.Calls.Count);
        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-ana", revoke.Body);
        Assert.Null(_store.Session);
        Assert.Null(_store.LastLinked);
        Assert.Null(await _service.GetCurrentAsync(Ct));
    }

    // ---------- Cierre de sesión ----------

    [Fact]
    public async Task LogoutAsync_SignedIn_RevokesRemoteRefreshToken()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old");
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        await _service.LogoutAsync();
        await _service.WhenBackgroundIdleAsync();

        var call = Assert.Single(_handler.Calls);
        Assert.Equal("/api/v1/auth/logout", call.Path);
        Assert.Contains("refresh-old", call.Body);
        Assert.Null(_store.Session);
    }

    [Fact]
    public async Task LogoutAsync_RevocationHangs_CompletesWithoutWaitingForIt()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old");
        var started = Gate();
        var release = Gate();
        _handler.Route("auth/logout").Hold(started, release, HttpStatusCode.NoContent);

        await _service.LogoutAsync();
        await started.Task.WaitAsync(SafetyNet.Limit);

        Assert.Null(_store.Session);
        Assert.Null(await _service.GetCurrentAsync(Ct));
        release.SetResult();
        await _service.WhenBackgroundIdleAsync();
    }

    // ---------- Estado y renovación ----------

    [Fact]
    public async Task GetAccessTokenAsync_TokenNearExpiry_RefreshesAndSavesRotatedToken()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", accessToken: "access-old", expiresAtUtc: Now.AddSeconds(30));
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"));

        var token = await _service.GetAccessTokenAsync(Ct);

        Assert.Equal(AccountResultStatus.Success, token.Status);
        Assert.Equal("access-new", token.AccessToken);
        Assert.Equal("refresh-new", _store.Session!.RefreshToken);
        var call = Assert.Single(_handler.Calls);
        Assert.Equal("/api/v1/auth/refresh", call.Path);
        Assert.Contains("refresh-old", call.Body);
    }

    [Fact]
    public async Task GetAccessTokenAsync_ConcurrentCalls_RefreshOnlyOnce()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", expiresAtUtc: Now.AddSeconds(30));
        var started = Gate();
        var release = Gate();
        _handler.Hold(started, release, HttpStatusCode.OK, FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"));

        var first = _service.GetAccessTokenAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit);
        var second = _service.GetAccessTokenAsync(Ct);
        release.SetResult();

        var results = await Task.WhenAll(first, second).WaitAsync(SafetyNet.Limit);

        Assert.All(results, r => Assert.Equal("access-new", r.AccessToken));
        Assert.Single(_handler.Calls);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshCancelledByCaller_ThrowsAndStillPersistsRotatedToken()
    {
        var original = Session(Ana, refreshToken: "refresh-old", expiresAtUtc: Now.AddSeconds(30));
        _store.Session = original;
        var started = Gate();
        var release = Gate();
        _handler.Route("auth/refresh").Hold(started, release, HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"));
        using var cts = new CancellationTokenSource();

        var call = _service.GetAccessTokenAsync(cts.Token);
        await started.Task.WaitAsync(SafetyNet.Limit);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(original, _store.Session);
        release.SetResult();
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal("refresh-new", _store.Session!.RefreshToken);
        Assert.Equal("access-new", _store.Session.AccessToken);
        Assert.Single(_handler.CallsTo("auth/refresh"));
    }

    [Fact]
    public async Task GetAccessTokenAsync_LogoutDuringHeldRefresh_CompletesAndRevokesNewToken()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", expiresAtUtc: Now.AddSeconds(30));
        var started = Gate();
        var release = Gate();
        _handler.Route("auth/refresh").Hold(started, release, HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent).Reply(HttpStatusCode.NoContent);

        var refresh = _service.GetAccessTokenAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit);
        await _service.LogoutAsync();

        Assert.Null(_store.Session);
        release.SetResult();
        var token = await refresh.WaitAsync(SafetyNet.Limit);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.NotSignedIn, token.Status);
        Assert.Null(_store.Session);
        Assert.Null(await _service.GetCurrentAsync(Ct));
        Assert.Equal(2, LogoutCalls.Count);
        Assert.Single(LogoutCalls.Where(c => c.Body.Contains("refresh-new")));
        Assert.Single(LogoutCalls.Where(c => c.Body.Contains("refresh-old")));
    }

    [Fact]
    public async Task LoginAsync_OtherAccountDuringHeldRefresh_KeepsNewSessionAndRevokesRefreshedToken()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", expiresAtUtc: Now.AddSeconds(30));
        var started = Gate();
        var release = Gate();
        _handler.Route("auth/refresh").Hold(started, release, HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"));
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accountId: Bea, email: "bea@studyflow.test", displayName: "Bea",
            refreshToken: "refresh-bea"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent).Reply(HttpStatusCode.NoContent);

        var refresh = _service.GetAccessTokenAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit);
        var login = await _service.LoginAsync("bea@studyflow.test", Password, Ct);
        Assert.Equal(AccountResultStatus.Success, login.Status);

        release.SetResult();
        var token = await refresh.WaitAsync(SafetyNet.Limit);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.NotSignedIn, token.Status);
        Assert.Equal(Bea, _store.Session!.AccountId);
        Assert.Equal("refresh-bea", _store.Session.RefreshToken);
        Assert.Equal(Bea, _store.LastLinked);
        Assert.Equal(2, LogoutCalls.Count);
        Assert.Single(LogoutCalls.Where(c => c.Body.Contains("refresh-old")));
        Assert.Single(LogoutCalls.Where(c => c.Body.Contains("refresh-new")));
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshRejectedWithInvalidRefreshToken_ClearsSessionAndReturnsSessionExpired()
    {
        _store.Session = Session(Ana, expiresAtUtc: Now.AddSeconds(30));
        _handler.ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.InvalidRefreshToken);

        var token = await _service.GetAccessTokenAsync(Ct);

        Assert.Equal(AccountResultStatus.SessionExpired, token.Status);
        Assert.Null(_store.Session);
        Assert.Null(await _service.GetCurrentAsync(Ct));
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshReturnsOtherAccount_ClearsSessionAndRevokesNewToken()
    {
        _store.Session = Session(Ana, expiresAtUtc: Now.AddSeconds(30));
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accountId: Bea, refreshToken: "refresh-bea"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        var token = await _service.GetAccessTokenAsync(Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.SessionExpired, token.Status);
        Assert.Null(_store.Session);
        var revoke = Assert.Single(LogoutCalls);
        Assert.Contains("refresh-bea", revoke.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null, false)]
    [InlineData(HttpStatusCode.Unauthorized, null, false)]
    [InlineData(HttpStatusCode.Unauthorized, null, true)]
    public async Task GetAccessTokenAsync_RefreshNotRejectedByApi_ReturnsServerUnavailableAndKeepsSession(
        HttpStatusCode status, string? code, bool html)
    {
        var original = Session(Ana, refreshToken: "refresh-old", accessToken: "access-old", expiresAtUtc: Now.AddSeconds(30));
        _store.Session = original;
        if (html) _handler.ReplyHtml(status);
        else _handler.ReplyProblem(status, code);

        var token = await _service.GetAccessTokenAsync(Ct);

        Assert.Equal(AccountResultStatus.ServerUnavailable, token.Status);
        Assert.Equal(original, _store.Session);
        Assert.Equal(Ana, (await _service.GetCurrentAsync(Ct))!.AccountId);
        var call = Assert.Single(_handler.Calls);
        Assert.Equal("/api/v1/auth/refresh", call.Path);
    }

    // ---------- Nombre visible (PUT /me) ----------

    [Fact]
    public async Task UpdateDisplayNameAsync_Unauthorized_RefreshesAndRetries()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", accessToken: "access-old");
        _handler.ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized)
                .Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new"))
                .Reply(HttpStatusCode.OK, FakeApiHandler.ProfileJson(displayName: "Ana Nueva"));

        var result = await _service.UpdateDisplayNameAsync("Ana Nueva", Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal("Ana Nueva", result.Account!.DisplayName);
        Assert.Equal("Ana Nueva", _store.Session!.DisplayName);
        Assert.Equal(3, _handler.Calls.Count);
        Assert.Equal("Bearer access-old", _handler.Calls[0].Authorization);
        Assert.Equal("/api/v1/auth/refresh", _handler.Calls[1].Path);
        Assert.Equal("Bearer access-new", _handler.Calls[2].Authorization);
    }
}
