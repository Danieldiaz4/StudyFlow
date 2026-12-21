using System.Net;
using System.Text.Json;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Estado de compartir, cola sin conexión (envío, reintentos, descartes) y cambios de cuenta de <see cref="SharingService"/>.</summary>
public sealed class SharingServiceOutboxTests : IAsyncDisposable
{
    private const string Posts = "me/posts";
    private const string Achievement = SharingTestData.FirstSession;
    private static readonly Guid Ana = SharingTestData.Ana;
    private readonly SharingHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string ReadAchievementId(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("achievementId").GetString()!;

    // ---------- Estado propio ----------

    [Fact]
    public async Task GetMySharingStateAsync_NetworkFailureWithQueuedPublish_ShowsPendingFromQueue()
    {
        await _h.PublishRowAsync(Achievement);
        _h.Handler.Route(Posts).Reply(HttpStatusCode.ServiceUnavailable);

        var state = await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);

        Assert.False(state.Value!.IsServerStateKnown);
        Assert.Equal(AchievementShareState.Pending, state.Value.StateOf(Achievement));
    }

    [Fact]
    public async Task RetractAchievementAsync_QueuedRetractOverConfirmedShare_ReturnsNotShared()
    {
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK,
            SharingTestData.PostsPage(SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement))));
        await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);
        _h.GoOffline();
        var callsBefore = _h.Handler.Calls.Count;

        var result = await _h.Service.RetractAchievementAsync(Achievement, Ct);
        var state = await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(AchievementShareState.NotShared, state.Value!.StateOf(Achievement));
        // Usa la caché confirmada: sin red no sale ninguna petición.
        Assert.Equal(callsBefore, _h.Handler.Calls.Count);
    }

    [Fact]
    public async Task RetractAchievementAsync_AfterPublish_KeepsSingleRowPerPost()
    {
        await _h.UnlockAsync(Achievement);
        _h.GoOffline();
        await _h.Service.ShareAchievementAsync(Achievement, Ct);

        await _h.Service.RetractAchievementAsync(Achievement, Ct);

        var row = Assert.Single(await _h.QueueAsync());
        Assert.Equal(SocialOutboxOperation.Retract, row.Operation);
        Assert.Equal(SharingTestData.PostIdFor(Ana, Achievement).ToString("D"), row.PostId);
    }

    // ---------- Vaciado de la cola ----------

    [Fact]
    public async Task FlushOutboxAsync_TwoRows_SendsInEnqueueOrder()
    {
        var t0 = SharingTestData.Now.UtcDateTime;
        await _h.PublishRowAsync("sessions-10", enqueuedAtUtc: t0.AddSeconds(2));
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: t0);
        await _h.PublishRowAsync("days-7", enqueuedAtUtc: t0.AddSeconds(1));
        _h.Handler.Reply(HttpStatusCode.Created, SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement)))
            .Reply(HttpStatusCode.Created, SharingTestData.Post(SharingTestData.PostIdFor(Ana, "days-7"), achievementId: "days-7"))
            .Reply(HttpStatusCode.Created, SharingTestData.Post(SharingTestData.PostIdFor(Ana, "sessions-10"), achievementId: "sessions-10"));

        await _h.Service.FlushOutboxAsync(Ct);

        var sent = _h.Handler.CallsTo(Posts).Select(c => ReadAchievementId(c.Body)).ToArray();
        Assert.Equal(new[] { Achievement, "days-7", "sessions-10" }, sent);
        Assert.Empty(await _h.QueueAsync());
    }

    [Fact]
    public async Task FlushOutboxAsync_CalledTwiceWhileRunning_RunsSingleLoop()
    {
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: SharingTestData.Now.UtcDateTime);
        await _h.PublishRowAsync("sessions-10", enqueuedAtUtc: SharingTestData.Now.UtcDateTime.AddSeconds(1));
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Hold(started, release, HttpStatusCode.Created, SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement)))
            .Reply(HttpStatusCode.Created, SharingTestData.Post(SharingTestData.PostIdFor(Ana, "sessions-10"), achievementId: "sessions-10"));

        var first = _h.Service.FlushOutboxAsync(Ct);
        await started.Task.WaitAsync(Ct);
        var second = _h.Service.FlushOutboxAsync(Ct);
        release.SetResult();
        await Task.WhenAll(first, second);

        // Un solo bucle: cada fila se envía una vez aunque se pidieran dos vaciados.
        Assert.Equal(2, _h.Handler.CallsTo(Posts).Count);
        Assert.Empty(await _h.QueueAsync());
    }

    [Theory]
    [InlineData(400, "invalid_achievement")]
    [InlineData(409, "post_limit")]
    public async Task FlushOutboxAsync_DefinitiveClientError_DiscardsRow(int status, string? code)
    {
        await _h.PublishRowAsync(Achievement);
        _h.Handler.Route(Posts).ReplyProblem((HttpStatusCode)status, code);

        await _h.Service.FlushOutboxAsync(Ct);

        Assert.Empty(await _h.QueueAsync());
    }

    [Fact]
    public async Task FlushOutboxAsync_RetractQueuedWhilePublishInFlight_KeepsRetractAndSendsIt()
    {
        await _h.UnlockAsync(Achievement);
        var postId = SharingTestData.PostIdFor(Ana, Achievement);
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Hold(started, release, HttpStatusCode.Created, SharingTestData.Post(postId));
        _h.Handler.Route($"me/posts/{postId:D}").Reply(HttpStatusCode.NoContent);

        await _h.Service.ShareAchievementAsync(Achievement, Ct);
        await started.Task.WaitAsync(Ct);
        // El publicar sigue en vuelo: la retirada sustituye la fila y no debe perderse al confirmarse el envío.
        var retract = await _h.Service.RetractAchievementAsync(Achievement, Ct);
        release.SetResult();
        await _h.Service.WhenIdleAsync();

        Assert.True(retract.IsSuccess);
        Assert.Empty(await _h.QueueAsync());
        var deletes = _h.Handler.Calls.Where(c => c.Method == HttpMethod.Delete).ToArray();
        Assert.Single(deletes);
        Assert.Single(_h.Handler.CallsTo(Posts));
    }

    // ---------- Cambios de cuenta ----------

    [Fact]
    public async Task AccountSignedOut_ClearsQueueAndCache()
    {
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK,
            SharingTestData.PostsPage(SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement))));
        await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);
        await _h.PublishRowAsync(SharingTestData.Days7, enqueuedAtUtc: SharingTestData.Now.UtcDateTime);
        _h.GoOffline();

        _h.SignOut(AccountChangeReason.SignedOut);
        await _h.Service.WhenIdleAsync();
        Assert.Empty(await _h.QueueAsync());

        // Sin caché: volver a entrar con la misma cuenta obliga a consultar al servidor de nuevo.
        _h.Connectivity.NetworkAccess = Microsoft.Maui.Networking.NetworkAccess.Internet;
        _h.SignIn(Ana);
        _h.Handler.Route(Posts).Reply(HttpStatusCode.ServiceUnavailable);
        var state = await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);

        Assert.False(state.Value!.IsServerStateKnown);
        Assert.Equal(AchievementShareState.NotShared, state.Value.StateOf(Achievement));
    }

    [Fact]
    public async Task AccountSessionExpired_KeepsQueue()
    {
        await _h.PublishRowAsync(Achievement);

        _h.SignOut(AccountChangeReason.SessionExpired);
        await _h.Service.WhenIdleAsync();

        Assert.Single(await _h.QueueAsync());
        Assert.Empty(_h.Handler.Calls);
    }
}
