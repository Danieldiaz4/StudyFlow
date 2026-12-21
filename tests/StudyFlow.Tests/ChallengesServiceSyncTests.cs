using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Sincronización de contribuciones: qué retos y sesiones se envían, sin solapes ni reenvíos, con un deviceId estable,
/// segundos contados en caché y reenvío de un conjunto confirmado cuando el servidor cuenta menos segundos.
/// </summary>
public sealed class ChallengesServiceSyncTests : IAsyncDisposable
{
    private static readonly Guid Active = ChallengeTestData.ActiveChallenge;
    private static readonly DateTime InsidePeriod = new(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc);
    private const string ValidDeviceId = "d0000000-0000-0000-0000-000000000042";
    private readonly ChallengesHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private void ReplyList(int mySeconds = 0) =>
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK,
            ChallengeTestData.ListJson(ChallengeTestData.SummaryJson(Active, mySeconds: mySeconds)));

    /// <summary>Cuerpo de <c>GET /challenges/{id}</c> con solo la propia cuenta (meta 60 min) como participante.</summary>
    private static string DetailJson(int mySeconds)
    {
        var body = ChallengeTestData.SummaryJson(Active, mySeconds: mySeconds);
        body["startDate"] = new DateOnly(2026, 11, 14);
        body["cancelReason"] = null;
        body["isProvisional"] = false;
        body["participants"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["accountId"] = ChallengeTestData.Ana, ["displayName"] = "Ana", ["state"] = "active", ["goalMinutes"] = 60,
                ["countedSeconds"] = mySeconds, ["met"] = mySeconds >= 3600, ["isOrganizer"] = false, ["isMe"] = true
            }
        };
        return ChallengeTestData.Json(body);
    }

    [Fact]
    public async Task SyncContributionsAsync_SendsOnlyActiveChallengesInWindowWithPeriodSessions()
    {
        var crossing = Guid.Parse("5e550000-0000-0000-0000-000000000001");
        var inside = Guid.Parse("5e550000-0000-0000-0000-000000000002");
        var afterEnd = Guid.Parse("5e550000-0000-0000-0000-000000000003");
        // Empieza el 13 a las 23:30 y termina después del inicio del periodo (el 14 a las 00:00).
        await _h.SaveSessionAsync(crossing, new DateTime(2026, 11, 13, 23, 30, 0, DateTimeKind.Utc), 3600);
        await _h.SaveSessionAsync(inside, InsidePeriod, 1800);
        await _h.SaveSessionAsync(afterEnd, new DateTime(2026, 11, 22, 9, 0, 0, DateTimeKind.Utc), 1800);
        _h.Handler.Route("challenges").Reply(HttpStatusCode.OK, ChallengeTestData.ListJson(
            ChallengeTestData.SummaryJson(Active),
            ChallengeTestData.SummaryJson(ChallengeTestData.OtherChallenge, status: "pending", myState: "invited", goal: null),
            ChallengeTestData.SummaryJson(ChallengeTestData.ThirdChallenge, status: "succeeded",
                start: new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), end: new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc),
                closes: new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc))));
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(2700));

        var result = await _h.Service.SyncContributionsAsync(Ct);

        Assert.True(result.IsSuccess);
        var put = Assert.Single(_h.Handler.Calls, c => c.Method == HttpMethod.Put);
        Assert.Contains($"/challenges/{Active:D}/contributions/", put.Path);
        using var body = JsonDocument.Parse(put.Body);
        var sessionIds = body.RootElement.GetProperty("sessions").EnumerateArray()
            .Select(s => s.GetProperty("sessionId").GetString()).ToArray();
        Assert.Equal(new[] { crossing.ToString("D"), inside.ToString("D") }, sessionIds);
    }

    [Fact]
    public async Task SyncContributionsAsync_OverlappingCalls_DoNotSendInParallelOrResendIdenticalSet()
    {
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList();
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Hold(started, release, HttpStatusCode.OK, ChallengeTestData.ContributionsJson(1800));

        var first = _h.Service.SyncContributionsAsync(Ct);
        await started.Task;
        var second = _h.Service.SyncContributionsAsync(Ct);

        // Mientras la primera petición está en vuelo, la segunda no envía nada.
        Assert.Equal(1, _h.PutCount);
        release.SetResult();
        Assert.True((await first).IsSuccess);
        Assert.True((await second).IsSuccess);
        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);
        Assert.Equal(1, _h.PutCount);
    }

    [Fact]
    public async Task SyncContributionsAsync_ChangedSet_UsesSameDeviceIdAsBefore()
    {
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList();
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(1800));
        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod.AddHours(-1), 900);
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(2700));

        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);

        var puts = _h.Handler.Calls.Where(c => c.Method == HttpMethod.Put).ToArray();
        Assert.Equal(2, puts.Length);
        var deviceId = _h.Preferences.Get<string>(PreferencesDeviceIdStore.Key, string.Empty, PreferencesDeviceIdStore.SharedName);
        Assert.True(Guid.TryParse(deviceId, out var parsed) && parsed != Guid.Empty);
        Assert.All(puts, put => Assert.EndsWith($"/contributions/{deviceId}", put.Path, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("no-es-un-guid", false)]
    [InlineData(ValidDeviceId, true)]
    public async Task SyncContributionsAsync_DeviceIdStore_ReusesValidIdOrSavesNewOne(string? stored, bool reusesStored)
    {
        var store = new FakeDeviceIdStore { Stored = stored };
        using var service = new ChallengesService(_h.Api, _h.Caller, _h.Db, store, _h.Time, NullLogger<ChallengesService>.Instance);
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList();
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(1800));

        Assert.True((await service.SyncContributionsAsync(Ct)).IsSuccess);

        if (reusesStored)
        {
            Assert.Empty(store.Writes);
        }
        else
        {
            var generated = Assert.Single(store.Writes);
            Assert.True(Guid.TryParse(generated, out var parsed) && parsed != Guid.Empty);
        }
        var put = Assert.Single(_h.Handler.Calls, c => c.Method == HttpMethod.Put);
        Assert.EndsWith($"/contributions/{store.Stored}", put.Path, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 3600, 2, true)]     // Llega a la meta: un cumplido más.
    [InlineData(3600, 1800, 0, false)] // Deja de cumplirla: uno menos.
    public async Task SyncContributionsAsync_CountedSecondsChangeMyGoal_UpdatesMySecondsMetCountAndParticipant(
        int initialSeconds, int countedSeconds, int expectedMetCount, bool expectedMet)
    {
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList(initialSeconds);
        _h.Handler.Route($"challenges/{Active:D}").Reply(HttpStatusCode.OK, DetailJson(initialSeconds));
        Assert.True((await _h.Service.GetChallengesAsync(forceRefresh: true, Ct)).IsSuccess);
        Assert.True((await _h.Service.GetChallengeAsync(Active, forceRefresh: true, Ct)).IsSuccess);
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(countedSeconds));
        var synced = 0;
        _h.Service.ContributionsSynced += (_, _) => synced++;

        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);

        var summary = Assert.Single(_h.Service.GetCachedChallenges()!.InProgress);
        Assert.Equal(countedSeconds, summary.MySeconds);
        Assert.Equal(expectedMetCount, summary.MetCount);
        Assert.Equal(expectedMet, summary.HasMetMyGoal);
        var detail = (await _h.Service.GetChallengeAsync(Active, forceRefresh: false, Ct)).Value!;
        Assert.True(detail.IsFromCache);
        Assert.Equal(expectedMetCount, detail.Summary.MetCount);
        var me = Assert.Single(detail.Participants, p => p.IsMe);
        Assert.Equal(countedSeconds, me.CountedSeconds);
        Assert.Equal(expectedMet, me.Met);
        Assert.Equal(1, synced);
    }

    [Fact]
    public async Task SyncContributionsAsync_ChallengeNotFound_RemovesItFromCacheAndStopsSending()
    {
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList();
        _h.Handler.ReplyProblem(HttpStatusCode.NotFound, "not_found");

        var first = await _h.Service.SyncContributionsAsync(Ct);
        var second = await _h.Service.SyncContributionsAsync(Ct);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Empty(_h.Service.GetCachedChallenges()!.InProgress);
        Assert.Equal(1, _h.PutCount);
        Assert.Single(_h.Handler.CallsTo("challenges"));
    }

    // Regresión: sesión ignorada porque ya llegó desde otro dispositivo que después deja de incluirla.

    [Fact]
    public async Task SyncContributionsAsync_ServerCountsFewerSecondsThanBefore_ResendsConfirmedSetBeforeMaxAge()
    {
        await _h.SaveSessionAsync(Guid.NewGuid(), InsidePeriod, 1800);
        ReplyList();
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(1800));
        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);

        // El otro dispositivo deja de incluir la sesión: la lista muestra menos segundos propios que los confirmados.
        ReplyList(0);
        var overview = await _h.Service.GetChallengesAsync(forceRefresh: true, Ct);
        Assert.Equal(0, Assert.Single(overview.Value!.InProgress).MySeconds);
        _h.Handler.Reply(HttpStatusCode.OK, ChallengeTestData.ContributionsJson(1800));

        Assert.True((await _h.Service.SyncContributionsAsync(Ct)).IsSuccess);

        Assert.Equal(2, _h.PutCount);
        Assert.Equal(1800, Assert.Single(_h.Service.GetCachedChallenges()!.InProgress).MySeconds);
    }
}
