using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Operaciones de amistades que se solapan entre sí.</summary>
public sealed class FriendsServiceConcurrencyTests : IDisposable
{
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Carla = FakeApiHandler.CarlaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceConcurrencyTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetSummaryAsync_AcceptDuringRefresh_DoesNotKeepStaleDataAndRepeatsOnce()
    {
        // Cache inicial: Carla pide amistad. La consulta forzada queda retenida mientras se acepta.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var incoming = FriendsTestData.Requests(
            [FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now)], []);
        _handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends());
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, incoming);
        await _service.GetSummaryAsync(cancellationToken: Ct);

        _handler.Route("friends").Hold(started, release, HttpStatusCode.OK, FriendsTestData.Friends());
        _handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")));
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, incoming);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, FriendsTestData.Requests([], []));
        var refresh = _service.GetSummaryAsync(forceRefresh: true, cancellationToken: Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);

        _handler.Route($"friend-requests/{FriendsTestData.RequestFromCarla:D}/accept")
            .Reply(HttpStatusCode.OK, FriendsTestData.Friend(Carla, "Carla"));
        var accepted = await _service.AcceptFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);
        release.TrySetResult();
        var result = await refresh;

        Assert.True(accepted.IsSuccess);
        Assert.True(result.IsSuccess);
        Assert.Equal(Carla, Assert.Single(result.Value!.Friends).AccountId);
        Assert.Empty(result.Value.Incoming);
        // Carga inicial + intento retenido (datos antiguos) + reintento tras el cambio.
        Assert.Equal(3, _handler.CallsTo("friends").Count);
        Assert.Equal(3, _handler.CallsTo("friend-requests").Count);

        var cached = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.True(cached.Value!.IsFromCache);
        Assert.Equal(Carla, Assert.Single(cached.Value.Friends).AccountId);
    }

    [Fact]
    public async Task CreateInvitationAsync_TwoSimultaneous_KeepsCodeWithLaterExpiry()
    {
        var earlierCode = "AAAA2222";
        var laterCode = "BBBB3333";
        _handler.Route("invitations").Reply(HttpStatusCode.OK, FriendsTestData.Invitation(earlierCode, FriendsTestData.EarlierExpiry));
        _handler.Route("invitations").Reply(HttpStatusCode.OK, FriendsTestData.Invitation(laterCode, FriendsTestData.Expires));

        var first = _service.CreateInvitationAsync(Ct);
        var second = _service.CreateInvitationAsync(Ct);
        await Task.WhenAll(first, second);

        _handler.Route("invitations/current").Reply(HttpStatusCode.OK,
            FriendsTestData.InvitationStatus(true, FriendsTestData.Expires));
        var current = await _service.GetInvitationAsync(Ct);
        Assert.Equal(laterCode, current.Value!.Code);
        Assert.Equal(FriendsTestData.Expires, current.Value.ExpiresAtUtc);
    }
}
