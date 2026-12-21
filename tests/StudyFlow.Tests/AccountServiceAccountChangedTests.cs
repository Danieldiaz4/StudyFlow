using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Cuándo <see cref="AccountService"/> lanza <see cref="IAuthenticatedApiCaller.AccountChanged"/>.</summary>
public sealed class AccountServiceAccountChangedTests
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
    private int _raised;

    public AccountServiceAccountChangedTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance);
        _service.AccountChanged += (_, _) => _raised++;
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountSession Session(Guid accountId, string accessToken = "access-old", DateTimeOffset? expiresAtUtc = null) =>
        new(accountId, accountId == Ana ? "ana@studyflow.test" : "bea@studyflow.test", accountId == Ana ? "Ana" : "Bea",
            accessToken, expiresAtUtc ?? Now.AddMinutes(15), "refresh-old");

    // ---------- Se lanza ----------

    [Fact]
    public async Task LogoutAsync_RaisedHandlerSeesNoAccount()
    {
        _store.Session = Session(Ana);
        Guid? seen = Ana;
        _service.AccountChanged += (_, _) => seen = _service.CurrentAccountId;

        await _service.LogoutAsync();

        Assert.Null(seen);
    }

    [Fact]
    public async Task LoginAsync_OtherAccountConfirmed_RaisesAfterNewAccountIsCurrent()
    {
        _store.Session = Session(Ana);
        _store.LastLinked = Ana;
        _handler.Route("auth/login").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accountId: Bea, email: "bea@studyflow.test", displayName: "Bea",
                accessToken: "access-bea", refreshToken: "refresh-bea"));
        Guid? seen = null;
        _service.AccountChanged += (_, _) => seen = _service.CurrentAccountId;

        var login = await _service.LoginAsync("bea@studyflow.test", Password, Ct);

        Assert.Equal(AccountResultStatus.AccountSwitchRequired, login.Status);
        Assert.Equal(0, _raised);
        var confirm = await _service.ConfirmAccountSwitchAsync(login.PendingSwitch!, Ct);

        Assert.True(confirm.IsSuccess);
        Assert.Equal(1, _raised);
        Assert.Equal(Bea, seen);
    }

    // ---------- No se lanza ----------

    [Fact]
    public async Task GetAccessTokenAsync_Renewal_DoesNotRaise()
    {
        _store.Session = Session(Ana, expiresAtUtc: Now.AddSeconds(30));
        _handler.Route("auth/refresh").Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accessToken: "access-2", refreshToken: "refresh-2"));

        var token = await _service.GetAccessTokenAsync(Ct);

        Assert.True(token.IsSuccess);
        Assert.Equal(0, _raised);
    }

    [Fact]
    public async Task LogoutAsync_ThrowingSubscriber_DoesNotBreakLogoutOrOtherSubscribers()
    {
        _store.Session = Session(Ana);
        _service.AccountChanged += (_, _) => throw new InvalidOperationException("suscriptor roto");

        await _service.LogoutAsync();

        Assert.Equal(1, _raised);
        Assert.Null(_store.Session);
        Assert.Null(_service.CurrentAccountId);
    }
}
