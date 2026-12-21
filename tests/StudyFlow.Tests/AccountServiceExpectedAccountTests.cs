using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Sobrecarga de <see cref="AccountService.CallAuthenticatedAsync{T}"/> con cuenta esperada.</summary>
public sealed class AccountServiceExpectedAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly Conexion _api;
    private readonly AccountService _service;

    public AccountServiceExpectedAccountTests()
    {
        _api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(_api, _store, _time, NullLogger<AccountService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sesión guardada de Ana con token vigente 15 minutos.</summary>
    private static AccountSession AnaSession(string accessToken = "access-old") =>
        new(Ana, "ana@studyflow.test", "Ana", accessToken, Now.AddMinutes(15), "refresh-old");

    [Fact]
    public async Task CallAuthenticatedAsync_ExpectedOtherAccount_ReturnsAccountMismatchWithoutCalling()
    {
        _store.Session = AnaSession();
        var invoked = false;

        var result = await _service.CallAuthenticatedAsync(Bea, (token, ct) =>
        {
            invoked = true;
            return Task.FromResult(token);
        }, Ct);

        Assert.True(result.IsAccountMismatch);
        Assert.False(result.IsSuccess);
        Assert.Equal(Ana, result.AccountId);
        Assert.False(invoked);
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task CallAuthenticatedAsync_UnauthorizedThenRefreshGivesOtherAccount_DoesNotRetryCall()
    {
        _store.Session = AnaSession();
        _handler.Route("me").ReplyProblem(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized);
        _handler.Route("auth/refresh").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accountId: Bea, accessToken: "access-bea", refreshToken: "refresh-bea"));

        var result = await _service.CallAuthenticatedAsync(Ana,
            (token, ct) => _api.GetMeAsync(token, ct), Ct);

        // Una renovación con otra cuenta cierra la sesión local (no hay reintento con un token ajeno).
        Assert.False(result.IsSuccess);
        Assert.Equal(AccountResultStatus.SessionExpired, result.SessionFailure);
        Assert.Single(_handler.CallsTo("me"));
        Assert.Null(_store.Session);
    }
}
