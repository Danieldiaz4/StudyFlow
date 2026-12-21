using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Aislamiento de la caché de amistades e invitación entre cuentas del mismo dispositivo.</summary>
public sealed class FriendsServiceIsolationTests : IDisposable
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

    public FriendsServiceIsolationTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void ReplySummary(string friends, string requests)
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, friends);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, requests);
    }

    private void ReplyCreateInvitation(string code) =>
        _handler.Route("invitations").Reply(HttpStatusCode.OK, FriendsTestData.Invitation(code, FriendsTestData.Expires));

    [Fact]
    public async Task SwitchAccount_Logout_EmptiesSummaryAndInvitation()
    {
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")), FriendsTestData.Requests([], []));
        ReplyCreateInvitation("ABCD2345");
        await _service.GetSummaryAsync(cancellationToken: Ct);
        await _service.CreateInvitationAsync(Ct);

        _caller.SwitchAccount(null);

        var summary = await _service.GetSummaryAsync(cancellationToken: Ct);
        var invitation = await _service.GetInvitationAsync(Ct);
        Assert.Equal(FriendsResultStatus.NotSignedIn, summary.Status);
        Assert.Null(summary.Value);
        Assert.Equal(FriendsResultStatus.NotSignedIn, invitation.Status);
        Assert.Null(invitation.Value);
    }

    [Fact]
    public async Task SwitchAccount_HeldResponseOfPreviousAccountArrivesLate_ReturnsAccountChangedAndIsNotStored()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Route("friends").Hold(started, release, HttpStatusCode.OK,
            FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")));
        _handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")));
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, FriendsTestData.Requests([], []));
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, FriendsTestData.Requests([], []));
        var pending = _service.GetSummaryAsync(forceRefresh: true, cancellationToken: Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);

        _caller.SwitchAccount(Bea);
        release.TrySetResult();
        var stale = await pending;
        var current = await _service.GetSummaryAsync(cancellationToken: Ct);

        Assert.Equal(FriendsResultStatus.AccountChanged, stale.Status);
        Assert.Null(stale.Value);
        Assert.False(current.Value!.IsFromCache);
        Assert.Equal(Bea, Assert.Single(current.Value.Friends).AccountId);
    }

    [Fact]
    public async Task SwitchAccount_MutationOfPreviousAccountArrivesLate_DoesNotTouchNewAccountCache()
    {
        ReplySummary(FriendsTestData.Friends(),
            FriendsTestData.Requests([FriendsTestData.Request(FriendsTestData.RequestFromCarla, Carla, "Carla", FriendsTestData.Now)], []));
        await _service.GetSummaryAsync(cancellationToken: Ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Route($"friend-requests/{FriendsTestData.RequestFromCarla:D}/reject")
            .Hold(started, release, HttpStatusCode.NoContent);
        var reject = _service.RejectFriendRequestAsync(FriendsTestData.RequestFromCarla, Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);

        _caller.SwitchAccount(Bea);
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")), FriendsTestData.Requests([], []));
        await _service.GetSummaryAsync(cancellationToken: Ct);
        release.TrySetResult();
        var result = await reject;

        Assert.Equal(FriendsResultStatus.AccountChanged, result.Status);
        var summary = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.True(summary.Value!.IsFromCache);
        Assert.Equal(Carla, Assert.Single(summary.Value.Friends).AccountId);
        Assert.Empty(summary.Value.Incoming);
    }

    [Fact]
    public async Task CurrentAccountChangedSilently_SummaryFromPreviousAccountIsNotReturned()
    {
        ReplySummary(FriendsTestData.Friends(FriendsTestData.Friend(Carla, "Carla")), FriendsTestData.Requests([], []));
        await _service.GetSummaryAsync(cancellationToken: Ct);
        _caller.SetCurrentAccountSilently(Bea);
        ReplySummary(FriendsTestData.Friends(), FriendsTestData.Requests([], []));

        var result = await _service.GetSummaryAsync(cancellationToken: Ct);

        Assert.False(result.Value!.IsFromCache);
        Assert.Empty(result.Value.Friends);
        Assert.Equal(2, _handler.CallsTo("friends").Count);
    }
}
