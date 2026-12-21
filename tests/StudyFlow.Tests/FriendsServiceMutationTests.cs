using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Caché del resumen tras cada cambio confirmado por el servidor.</summary>
public sealed class FriendsServiceMutationTests : IDisposable
{
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Carla = FakeApiHandler.CarlaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceMutationTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Requests(string[] incoming, string[] outgoing) => FriendsTestData.Requests(incoming, outgoing);

    /// <summary>Carga el resumen en caché con el contenido indicado.</summary>
    private async Task LoadSummaryAsync(string friends, string requests)
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, friends);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, requests);
        var loaded = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.True(loaded.IsSuccess);
    }

    /// <summary>Resumen de la caché (sin red): la prueba de que el cambio quedó aplicado.</summary>
    private async Task<FriendsSummary> CachedSummaryAsync()
    {
        var before = _handler.Calls.Count;
        var result = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.Equal(before, _handler.Calls.Count);
        Assert.True(result.Value!.IsFromCache);
        return result.Value;
    }

    [Fact]
    public async Task SendFriendRequestAsync_Success_AddsToOutgoingCache()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(), Requests([], []));
        _handler.Route("friend-requests").Reply(HttpStatusCode.Created,
            FriendsTestData.Request(FriendsTestData.NewRequest, Carla, "Carla", FriendsTestData.Now));

        var result = await _service.SendFriendRequestAsync("ABCD-EFGH", Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(FriendsTestData.NewRequest, result.Value!.Id);
        var summary = await CachedSummaryAsync();
        Assert.Equal(FriendsTestData.NewRequest, Assert.Single(summary.Outgoing).Id);
    }

    [Fact]
    public async Task AcceptFriendRequestAsync_Success_MovesToFriendsAndClearsRequestsWithThatPerson()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(),
            Requests(
                [FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now),
                 FriendsTestData.Request(FriendsTestData.SecondRequestFromCarla, Carla, "Carla", FriendsTestData.Now)],
                [FriendsTestData.Request(FriendsTestData.RequestToCarla, Carla, "Carla", FriendsTestData.Now)]));
        _handler.Route($"friend-requests/{FriendsTestData.RequestFromCarla:D}/accept")
            .Reply(HttpStatusCode.OK, FriendsTestData.Friend(Carla, "Carla"));

        var result = await _service.AcceptFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);

        Assert.True(result.IsSuccess);
        var summary = await CachedSummaryAsync();
        Assert.Equal(Carla, Assert.Single(summary.Friends).AccountId);
        Assert.Empty(summary.Incoming);
        Assert.Empty(summary.Outgoing);
    }

    [Fact]
    public async Task AcceptFriendRequestAsync_RequestNotFound_RemovesRequestFromCache()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(),
            Requests([FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now)], []));
        _handler.Route($"friend-requests/{FriendsTestData.RequestFromCarla:D}/accept")
            .ReplyProblem(HttpStatusCode.NotFound, ApiErrorCodes.RequestNotFound);

        var result = await _service.AcceptFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);

        Assert.Equal(FriendsResultStatus.RequestNotFound, result.Status);
        var summary = await CachedSummaryAsync();
        Assert.Empty(summary.Incoming);
        Assert.Empty(summary.Friends);
    }

    [Fact]
    public async Task RemoveFriendAsync_Success_RemovesFriend()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")), Requests([], []));
        _handler.Route($"friends/{Carla:D}").Reply(HttpStatusCode.NoContent);

        var result = await _service.RemoveFriendAsync(Carla, Ct);

        Assert.True(result.IsSuccess);
        Assert.Empty((await CachedSummaryAsync()).Friends);
    }

    [Fact]
    public async Task NetworkFailures_LeaveCacheUntouched()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(),
            Requests([FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now)], []));
        _connectivity.NetworkAccess = NetworkAccess.None;

        var offline = await _service.RejectFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);

        Assert.Equal(FriendsResultStatus.NoNetwork, offline.Status);
        _connectivity.NetworkAccess = NetworkAccess.Internet;
        _handler.Route($"friend-requests/{FriendsTestData.RequestFromCarla:D}/reject").Fail(new HttpRequestException("sin conexión"));

        var failed = await _service.RejectFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);

        Assert.Equal(FriendsResultStatus.ServerUnavailable, failed.Status);
        Assert.Single((await CachedSummaryAsync()).Incoming);
    }
}
