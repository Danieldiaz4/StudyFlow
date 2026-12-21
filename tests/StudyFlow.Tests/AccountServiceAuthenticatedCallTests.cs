using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary><see cref="AccountService.CallAuthenticatedAsync{T}"/>: token vigente, renovación y cierre por rechazo.</summary>
public sealed class AccountServiceAuthenticatedCallTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly Conexion _api;
    private readonly AccountService _service;

    public AccountServiceAuthenticatedCallTests()
    {
        _api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(_api, _store, _time, NullLogger<AccountService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sesión guardada de Ana; por defecto el token caduca dentro de 15 minutos.</summary>
    private static AccountSession Session(string accessToken = "access-old", DateTimeOffset? expiresAtUtc = null) =>
        new(Ana, "ana@studyflow.test", "Ana", accessToken, expiresAtUtc ?? Now.AddMinutes(15), "refresh-old");

    private Task<AuthenticatedCallResult<AccountProfileResponse>> CallMeAsync() =>
        _service.CallAuthenticatedAsync((token, ct) => _api.GetMeAsync(token, ct), Ct);

    [Fact]
    public async Task CallAuthenticatedAsync_ValidSession_ReturnsValueWithAccountIdAndBearer()
    {
        _store.Session = Session();
        _handler.Route("me").Reply(HttpStatusCode.OK, FakeApiHandler.ProfileJson());

        var result = await CallMeAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(Ana, result.AccountId);
        Assert.Equal(Ana, result.Value!.AccountId);
        Assert.Equal("Bearer access-old", Assert.Single(_handler.CallsTo("me")).Authorization);
        Assert.Empty(_handler.CallsTo("auth/refresh"));
    }

    [Fact]
    public async Task CallAuthenticatedAsync_OneUnauthorizedThenSuccess_RefreshesExactlyOnceAndRetries()
    {
        _store.Session = Session();
        _handler.Route("me").ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized);
        _handler.Route("me").Reply(HttpStatusCode.OK, FakeApiHandler.ProfileJson());
        _handler.Route("auth/refresh").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-2", refreshToken: "refresh-2"));

        var result = await CallMeAsync();

        Assert.True(result.IsSuccess);
        Assert.Single(_handler.CallsTo("auth/refresh"));
        var calls = _handler.CallsTo("me");
        Assert.Equal(2, calls.Count);
        Assert.Equal("Bearer access-old", calls[0].Authorization);
        Assert.Equal("Bearer access-2", calls[1].Authorization);
        Assert.Equal("refresh-2", _store.Session!.RefreshToken);
    }

    [Fact]
    public async Task CallAuthenticatedAsync_TwoUnauthorized_ReturnsSessionExpiredAndClearsSession()
    {
        _store.Session = Session();
        _handler.Route("me").ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized);
        _handler.Route("me").ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized);
        _handler.Route("auth/refresh").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-2", refreshToken: "refresh-2"));

        var result = await CallMeAsync();

        Assert.Equal(AccountResultStatus.SessionExpired, result.SessionFailure);
        Assert.Null(result.Value);
        Assert.Null(_store.Session);
        Assert.Null(_service.CurrentAccountId);
        Assert.Single(_handler.CallsTo("auth/refresh"));
    }
}
