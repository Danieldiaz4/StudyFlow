using System.Net;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Caché en memoria de <see cref="ChallengesService"/>: sin red y ligada a la cuenta.</summary>
public sealed class ChallengesServiceCacheTests : IAsyncDisposable
{
    private static readonly Guid Active = ChallengeTestData.ActiveChallenge;
    private static readonly Guid Other = ChallengeTestData.OtherChallenge;
    private readonly ChallengesHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    [Fact]
    public async Task GetChallengesAsync_NetworkFailure_ReturnsCachedOverviewMarkedAsCache()
    {
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK, ChallengeTestData.ListJson(ChallengeTestData.SummaryJson(Active)));
        Assert.True((await _h.Service.GetChallengesAsync(forceRefresh: true, Ct)).IsSuccess);
        _h.GoOffline();

        var result = await _h.Service.GetChallengesAsync(forceRefresh: true, Ct);

        Assert.Equal(ChallengesResultStatus.NoNetwork, result.Status);
        Assert.NotNull(result.Value);
        Assert.True(result.Value.IsFromCache);
        Assert.Equal(Active, Assert.Single(result.Value.InProgress).Id);
    }

    [Fact]
    public async Task GetChallengesAsync_AccountChanged_DropsPreviousAccountCache()
    {
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK, ChallengeTestData.ListJson(ChallengeTestData.SummaryJson(Active)));
        await _h.Service.GetChallengesAsync(forceRefresh: true, Ct);
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK, ChallengeTestData.ListJson(ChallengeTestData.SummaryJson(Other)));

        _h.Caller.SwitchAccount(ChallengeTestData.Bea);

        Assert.Null(_h.Service.GetCachedChallenges());
        var result = await _h.Service.GetChallengesAsync(forceRefresh: false, Ct);
        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.IsFromCache);
        Assert.Equal(Other, Assert.Single(result.Value.InProgress).Id);
    }

    [Fact]
    public async Task GetChallengesAsync_AccountChangedDuringFetch_DiscardsPreviousAccountResponse()
    {
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Route("challenges").Hold(started, release, HttpStatusCode.OK,
            ChallengeTestData.ListJson(ChallengeTestData.SummaryJson(Active)));
        var pending = _h.Service.GetChallengesAsync(forceRefresh: true, Ct);
        await started.Task;
        _h.Caller.SwitchAccount(ChallengeTestData.Bea);
        release.SetResult();

        var result = await pending;

        Assert.Equal(ChallengesResultStatus.AccountChanged, result.Status);
        Assert.Null(result.Value);
        // La respuesta de Ana no se ha guardado: la siguiente consulta de Bea llega vacía, no con los retos de Ana.
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK, ChallengeTestData.ListJson());
        var next = await _h.Service.GetChallengesAsync(forceRefresh: false, Ct);
        Assert.True(next.Value!.IsEmpty);
    }
}
