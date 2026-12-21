using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Operaciones de <see cref="AccountService"/> que se solapan con un cierre de sesión o un cambio de cuenta.</summary>
public sealed class AccountServiceRaceTests
{
    private const string Password = "Clave-Secreta-2026";
    private const string InvalidRefreshProblem =
        "{\"title\":\"Error\",\"status\":401,\"code\":\"" + ApiErrorCodes.InvalidRefreshToken + "\"}";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly AccountService _service;

    public AccountServiceRaceTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static AccountSession Session(Guid accountId, string refreshToken = "refresh-old", string accessToken = "access-old",
        DateTimeOffset? expiresAtUtc = null) =>
        new(accountId, "ana@studyflow.test", "Ana", accessToken, expiresAtUtc ?? Now.AddMinutes(15), refreshToken);

    [Fact]
    public async Task GetAccessTokenAsync_InvalidRefreshTokenAnsweredAfterSwitchingAccount_KeepsNewSession()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old", expiresAtUtc: Now.AddSeconds(30));
        var started = Gate();
        var release = Gate();
        _handler.Route("auth/refresh").Hold(started, release, HttpStatusCode.Unauthorized, InvalidRefreshProblem);
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accountId: Bea, email: "bea@studyflow.test", displayName: "Bea",
            refreshToken: "refresh-bea"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        var refresh = _service.GetAccessTokenAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit);
        var login = await _service.LoginAsync("bea@studyflow.test", Password, Ct);
        Assert.Equal(AccountResultStatus.Success, login.Status);

        // La renovación de Ana llega rechazada cuando ya hay otra sesión: no debe tocarla.
        release.SetResult();
        var token = await refresh.WaitAsync(SafetyNet.Limit);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.NotSignedIn, token.Status);
        Assert.Equal(Bea, _store.Session!.AccountId);
        Assert.Equal("refresh-bea", _store.Session.RefreshToken);
        Assert.Equal(Bea, _store.LastLinked);
        Assert.Equal(Bea, (await _service.GetCurrentAsync(Ct))!.AccountId);
        // Solo se revoca la sesión anterior de Ana, que el acceso a Bea sustituyó.
        var revoke = Assert.Single(_handler.CallsTo("auth/logout"));
        Assert.Contains("refresh-old", revoke.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateDisplayNameAsync_SessionEndsWhileRequestInFlight_ResultIsNotSignedInAndNothingOfOldAccountIsSaved(
        bool switchAccount)
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old");
        var started = Gate();
        var release = Gate();
        _handler.Route("me").Hold(started, release, HttpStatusCode.OK, FakeApiHandler.ProfileJson(displayName: "Ana Nueva"));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accountId: Bea, email: "bea@studyflow.test", displayName: "Bea",
            refreshToken: "refresh-bea"));

        var update = _service.UpdateDisplayNameAsync("Ana Nueva", Ct);
        await started.Task.WaitAsync(SafetyNet.Limit);
        if (switchAccount)
            Assert.Equal(AccountResultStatus.Success, (await _service.LoginAsync("bea@studyflow.test", Password, Ct)).Status);
        else
            await _service.LogoutAsync();
        var savesBefore = _store.SaveCount;

        release.SetResult();
        var result = await update.WaitAsync(SafetyNet.Limit);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.NotSignedIn, result.Status);
        Assert.Equal(savesBefore, _store.SaveCount);
        Assert.NotEqual((Guid?)Ana, _store.Session?.AccountId);
        Assert.NotEqual("Ana Nueva", _store.Session?.DisplayName);
        var current = await _service.GetCurrentAsync(Ct);
        if (switchAccount)
        {
            Assert.Equal(Bea, current!.AccountId);
            Assert.Equal(Bea, _store.Session!.AccountId);
        }
        else
        {
            Assert.Null(current);
            Assert.Null(_store.Session);
        }
        // La sesión de Ana se revoca una sola vez, ni antes ni después de la respuesta del PUT.
        var revoke = Assert.Single(_handler.CallsTo("auth/logout"));
        Assert.Contains("refresh-old", revoke.Body);
    }
}
