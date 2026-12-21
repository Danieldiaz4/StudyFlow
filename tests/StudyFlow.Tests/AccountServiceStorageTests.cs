using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Comportamiento de <see cref="AccountService"/> cuando el almacén de sesión no se puede leer.</summary>
public sealed class AccountServiceStorageTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly AccountService _service;

    public AccountServiceStorageTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountSession Session(Guid accountId, string refreshToken = "refresh-old", string accessToken = "access-old",
        DateTimeOffset? expiresAtUtc = null) =>
        new(accountId, "ana@studyflow.test", "Ana", accessToken, expiresAtUtc ?? Now.AddMinutes(15), refreshToken);

    [Fact]
    public async Task GetCurrentAsync_ReadFailsThenRecovers_ReturnsNullThenAccountOnNextCall()
    {
        _store.Session = Session(Ana);
        _store.ReadFails = true;

        Assert.Null(await _service.GetCurrentAsync(Ct));

        _store.ReadFails = false;
        Assert.Equal(Ana, (await _service.GetCurrentAsync(Ct))!.AccountId);
        Assert.Equal(2, _store.LoadCount);
    }

    [Fact]
    public async Task LogoutAsync_ReadFails_ClearsStoreWithoutRevokingRemoteSession()
    {
        _store.Session = Session(Ana, refreshToken: "refresh-old");
        _store.ReadFails = true;

        await _service.LogoutAsync();
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(1, _store.ClearCount);
        Assert.Empty(_handler.CallsTo("auth/logout"));
        Assert.Empty(_handler.Calls);
        Assert.Null(await _service.GetCurrentAsync(Ct));
    }
}
