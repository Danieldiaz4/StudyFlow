using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Resumen de amistades: consulta al servidor, caché, orden y renovación del token.</summary>
public sealed class FriendsServiceSummaryTests : IDisposable
{
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private static readonly Guid Carla = FakeApiHandler.CarlaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceSummaryTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Encola una respuesta para las dos GET del resumen (amigos y solicitudes).</summary>
    private void ReplySummary(string friends, string requests)
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, friends);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, requests);
    }

    [Fact]
    public async Task GetSummaryAsync_FirstCall_FetchesBothListsWithBearer()
    {
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")),
            FriendsTestData.Requests([FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now)], []));

        var result = await _service.GetSummaryAsync(cancellationToken: Ct);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.IsFromCache);
        Assert.Equal(Bea, Assert.Single(result.Value.Friends).AccountId);
        Assert.Equal(FriendsTestData.RequestFromCarla, Assert.Single(result.Value.Incoming).Id);
        Assert.Empty(result.Value.Outgoing);
        Assert.Equal("Bearer " + FakeAuthenticatedApiCaller.AccessToken, Assert.Single(_handler.CallsTo("friends")).Authorization);
        Assert.Single(_handler.CallsTo("friend-requests"));
    }

    [Fact]
    public async Task GetSummaryAsync_SecondCall_ReturnsCacheWithoutNetwork()
    {
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")), FriendsTestData.Requests([], []));
        await _service.GetSummaryAsync(cancellationToken: Ct);
        var callsBefore = _handler.Calls.Count;

        var second = await _service.GetSummaryAsync(cancellationToken: Ct);

        Assert.True(second.IsSuccess);
        Assert.True(second.Value!.IsFromCache);
        Assert.Equal(callsBefore, _handler.Calls.Count);
        Assert.Equal(Bea, Assert.Single(second.Value.Friends).AccountId);
    }

    [Fact]
    public async Task GetSummaryAsync_ServerFailureWithCache_ReturnsErrorAndCachedValue()
    {
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")), FriendsTestData.Requests([], []));
        await _service.GetSummaryAsync(cancellationToken: Ct);
        _handler.Route("friends").ReplyHtml(HttpStatusCode.ServiceUnavailable);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, FriendsTestData.Requests([], []));

        var result = await _service.GetSummaryAsync(forceRefresh: true, cancellationToken: Ct);

        Assert.Equal(FriendsResultStatus.ServerUnavailable, result.Status);
        Assert.NotNull(result.Value);
        Assert.Equal(Bea, Assert.Single(result.Value.Friends).AccountId);
    }

    [Fact]
    public async Task GetSummaryAsync_OneListFailsAndOtherSucceeds_ReturnsFailureWithoutValue()
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends());
        _handler.Route("friend-requests").ReplyHtml(HttpStatusCode.InternalServerError);

        var result = await _service.GetSummaryAsync(cancellationToken: Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal(FriendsResultStatus.ServerUnavailable, result.Status);
        Assert.Null(result.Value);
    }
}
