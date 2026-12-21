using System.Net;
using System.Text.Json;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Regresiones de la revisión de la etapa 3 (compartir logros) sobre <see cref="SharingService"/>: cambios de cuenta
/// silenciosos, orden y reintentos de la cola, reenvío de fecha, vitrina serializada y agrupada, y destacados compartidos.
/// </summary>
public sealed class SharingServiceReviewFixesTests : IAsyncDisposable
{
    private const string Posts = "me/posts";
    private const string Showcase = "me/showcase";
    private const string Feed = "feed";
    private const string Achievement = SharingTestData.FirstSession;
    private const string Other = SharingTestData.Sessions10;
    private const string Third = SharingTestData.Days7;
    private static readonly Guid Ana = SharingTestData.Ana;
    private static readonly Guid Bea = SharingTestData.Bea;
    private readonly SharingHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Respuesta de creación (201) de una publicación de logro de Ana.</summary>
    private static string Created(string achievementId) =>
        SharingTestData.Post(SharingTestData.PostIdFor(Ana, achievementId), achievementId: achievementId);

    /// <summary>Elementos de <c>GET me/posts</c> con los logros indicados publicados por Ana.</summary>
    private static string[] Shared(params string[] achievementIds) =>
        achievementIds.Select(Created).ToArray();

    private IReadOnlyList<FakeApiHandler.ApiCall> Requests(string path, HttpMethod method) =>
        _h.Handler.CallsTo(path).Where(c => c.Method == method).ToArray();

    private static string[] ReadAchievementIds(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("achievementIds").EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static string ReadAchievementId(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("achievementId").GetString()!;

    private static DateTime ReadOccurredAt(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("occurredAtUtc").GetDateTime();

    // ---------- Vaciado: cuenta silenciosa ----------

    [Fact]
    public async Task FlushOutboxAsync_SilentSwitchWhileFirstRowInFlight_SecondRowIsNotSent()
    {
        var t0 = SharingTestData.Now.UtcDateTime;
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: t0);
        await _h.PublishRowAsync(Other, enqueuedAtUtc: t0.AddSeconds(1));
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Route(Posts).Hold(started, release, HttpStatusCode.Created, Created(Achievement))
            .Reply(HttpStatusCode.Created, Created(Other));

        var flush = _h.Service.FlushOutboxAsync(Ct);
        await started.Task.WaitAsync(Ct);
        _h.Caller.SetCurrentAccountSilently(Bea);
        release.SetResult();
        await flush;
        await _h.Service.WhenIdleAsync();

        Assert.Single(Requests(Posts, HttpMethod.Post));
        var row = Assert.Single(await _h.QueueAsync(Ana));
        Assert.Equal(Other, row.AchievementId);
        Assert.Equal(0, row.Attempts);
    }

    // ---------- Actividad y reacciones con la cuenta de la caché ----------

    [Fact]
    public async Task ReactAsync_FeedLoadedForAnaThenSwitchedSilently_ReturnsAccountChangedWithoutCall()
    {
        var postId = Guid.NewGuid();
        _h.Handler.Route(Feed).Reply(HttpStatusCode.OK,
            SharingTestData.FeedPage("cursor-1", SharingTestData.FeedItem(postId, Ana, "Ana")));
        await _h.Service.GetFeedAsync(null, Ct);
        _h.Caller.SetCurrentAccountSilently(Bea);
        var callsBefore = _h.Handler.Calls.Count;

        var result = await _h.Service.ReactAsync(postId, ReactionType.Applause, Ct);

        Assert.Equal(SharingResultStatus.AccountChanged, result.Status);
        Assert.Equal(callsBefore, _h.Handler.Calls.Count);
    }

    // ---------- Fallos generales: no gastan intentos (una retirada no se pierde con la API caída) ----------

    [Fact]
    public async Task FlushOutboxAsync_RetractTimesOutManyFlushes_StaysQueuedAndIsSentWhenNetworkReturns()
    {
        var retractedPost = SharingTestData.PostIdFor(Ana, Achievement);
        var path = $"me/posts/{retractedPost:D}";
        await _h.Db.EnqueueSocialAsync(SharingHarness.Row(retractedPost, SocialOutboxOperation.Retract));
        const int flushes = SharingServiceAttemptsLimit + 2;
        for (var i = 0; i < flushes; i++) _h.Handler.Route(path).Fail(new TaskCanceledException("tiempo agotado"));

        for (var i = 0; i < flushes; i++) await _h.Service.FlushOutboxAsync(Ct);

        var row = Assert.Single(await _h.QueueAsync());
        Assert.Equal(SocialOutboxOperation.Retract, row.Operation);
        Assert.Equal(0, row.Attempts);
        Assert.Contains("Timeout", row.LastError);

        _h.Handler.Route(path).Reply(HttpStatusCode.NoContent);
        await _h.Service.FlushOutboxAsync(Ct);

        Assert.Empty(await _h.QueueAsync());
        Assert.Equal(flushes + 1, Requests(path, HttpMethod.Delete).Count);
    }

    // ---------- Orden: retiradas primero ----------

    [Fact]
    public async Task FlushOutboxAsync_RetractEnqueuedAfterPublish_SendsRetractBeforePublish()
    {
        var t0 = SharingTestData.Now.UtcDateTime;
        var retractedPost = SharingTestData.PostIdFor(Ana, Other);
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: t0);
        await _h.Db.EnqueueSocialAsync(SharingHarness.Row(retractedPost, SocialOutboxOperation.Retract,
            achievementId: Other, enqueuedAtUtc: t0.AddSeconds(1)));
        _h.Handler.Route($"me/posts/{retractedPost:D}").Reply(HttpStatusCode.NoContent);
        _h.Handler.Route(Posts).Reply(HttpStatusCode.Created, Created(Achievement));

        await _h.Service.FlushOutboxAsync(Ct);

        var order = _h.Handler.Calls.Where(c => c.Method == HttpMethod.Delete || c.Method == HttpMethod.Post)
            .Select(c => c.Method).ToArray();
        Assert.Equal(new[] { HttpMethod.Delete, HttpMethod.Post }, order);
        Assert.Empty(await _h.QueueAsync());
    }

    // ---------- Fallos propios de una fila: se anota y sigue la siguiente ----------

    [Theory]
    [InlineData(500, false)]
    [InlineData(200, true)]   // 200 con cuerpo fuera de contrato
    public async Task FlushOutboxAsync_PublishFailsForOneRow_CountsAttemptAndSendsNextRow(int status, bool invalidBody)
    {
        var t0 = SharingTestData.Now.UtcDateTime;
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: t0);
        await _h.PublishRowAsync(Other, enqueuedAtUtc: t0.AddSeconds(1));
        var route = _h.Handler.Route(Posts);
        if (invalidBody) route.Reply(HttpStatusCode.OK, "no es json");
        else route.ReplyProblem((HttpStatusCode)status, null);
        route.Reply(HttpStatusCode.Created, Created(Other));

        await _h.Service.FlushOutboxAsync(Ct);

        var row = Assert.Single(await _h.QueueAsync());
        Assert.Equal(Achievement, row.AchievementId);
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.LastError);
        var sent = Requests(Posts, HttpMethod.Post);
        Assert.Equal(2, sent.Count);
        Assert.Equal(Other, ReadAchievementId(sent[1].Body));
    }

    // ---------- Fallos generales: cortan el vaciado ----------

    [Theory]
    [InlineData(429)]
    [InlineData(0)]   // tiempo agotado
    [InlineData(503)]
    public async Task FlushOutboxAsync_GeneralFailure_NotesErrorWithoutAttemptAndStopsBeforeNextRow(int status)
    {
        var t0 = SharingTestData.Now.UtcDateTime;
        await _h.PublishRowAsync(Achievement, enqueuedAtUtc: t0);
        await _h.PublishRowAsync(Other, enqueuedAtUtc: t0.AddSeconds(1));
        var route = _h.Handler.Route(Posts);
        if (status == 0) route.Fail(new TaskCanceledException("tiempo agotado"));
        else if (status == 429) route.Reply(HttpStatusCode.TooManyRequests, null, TimeSpan.FromSeconds(30));
        else route.ReplyProblem((HttpStatusCode)status, null);

        await _h.Service.FlushOutboxAsync(Ct);

        var rows = await _h.QueueAsync();
        Assert.Equal(2, rows.Count);
        var failed = rows.Single(r => r.AchievementId == Achievement);
        Assert.Equal(0, failed.Attempts);
        Assert.NotNull(failed.LastError);
        Assert.Equal(0, rows.Single(r => r.AchievementId == Other).Attempts);
        Assert.Single(Requests(Posts, HttpMethod.Post));
    }

    // ---------- Tope de intentos ----------

    [Fact]
    public async Task FlushOutboxAsync_RowAtNineAttemptsFailsAgain_IsDiscarded()
    {
        var row = SharingHarness.Row(SharingTestData.PostIdFor(Ana, Achievement), SocialOutboxOperation.Publish);
        row.Attempts = SharingServiceAttemptsLimit - 1;
        await _h.Db.EnqueueSocialAsync(row);
        _h.Handler.Route(Posts).ReplyProblem(HttpStatusCode.InternalServerError, null);

        await _h.Service.FlushOutboxAsync(Ct);

        Assert.Empty(await _h.QueueAsync());
    }

    // ---------- Publicación envenenada seguida de una retirada ----------

    // ---------- Fecha futura rechazada por el servidor: un reenvío ----------

    [Fact]
    public async Task FlushOutboxAsync_OccurredAtRejectedOnly_ResendsOnceWithCurrentTime()
    {
        await _h.PublishRowAsync(Achievement);
        _h.Time.Advance(TimeSpan.FromHours(1));
        var errors = new { occurredAtUtc = new[] { "La fecha no es válida." } };
        _h.Handler.Route(Posts).ReplyProblem(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationFailed, errors)
            .Reply(HttpStatusCode.Created, Created(Achievement));

        await _h.Service.FlushOutboxAsync(Ct);

        var sent = Requests(Posts, HttpMethod.Post);
        Assert.Equal(2, sent.Count);
        Assert.Equal(SharingTestData.Now.UtcDateTime, ReadOccurredAt(sent[0].Body));
        Assert.Equal(_h.Time.GetUtcNow().UtcDateTime, ReadOccurredAt(sent[1].Body));
        Assert.Empty(await _h.QueueAsync());
    }

    // ---------- Vitrina: publicaciones serializadas y agrupadas ----------

    [Fact]
    public async Task PublishShowcaseAsync_ThreeCallsWhileFirstPutHeld_SecondAndThirdShareOnePutWithThirdList()
    {
        var started = NewGate();
        var release = NewGate();
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK, SharingTestData.PostsPage(Shared(Achievement, Other, Third)));
        _h.Handler.Route(Showcase).Hold(started, release, HttpStatusCode.OK, SharingTestData.Showcase(Achievement))
            .Reply(HttpStatusCode.OK, SharingTestData.Showcase(Third));

        var first = _h.Service.PublishShowcaseAsync([Achievement], Ct);
        await started.Task.WaitAsync(Ct);
        var second = _h.Service.PublishShowcaseAsync([Other], Ct);
        var third = _h.Service.PublishShowcaseAsync([Third], Ct);
        release.SetResult();
        await Task.WhenAll(first, second, third);
        await _h.Service.WhenIdleAsync();

        var puts = Requests(Showcase, HttpMethod.Put);
        Assert.Equal(2, puts.Count);
        Assert.Equal(new[] { Third }, ReadAchievementIds(puts[1].Body));
        var secondResult = await second;
        var thirdResult = await third;
        Assert.True(secondResult.IsSuccess);
        Assert.Equal(thirdResult.Value!.ToArray(), secondResult.Value!.ToArray());
    }

    // ---------- Destacados locales compartidos ----------

    // ---------- Primer vaciado de la cuenta ----------

    [Fact]
    public async Task FlushOutboxAsync_EmptyQueueWithSharedFeatured_PutsShowcaseOnceForFirstFlush()
    {
        await _h.UnlockAsync(Achievement);
        await _h.Db.SaveFeaturedAchievementsAsync([Achievement]);
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK, SharingTestData.PostsPage(Shared(Achievement)));
        _h.Handler.Route(Showcase).Reply(HttpStatusCode.OK, SharingTestData.Showcase(Achievement));

        await _h.Service.FlushOutboxAsync(Ct);
        await _h.Service.WhenIdleAsync();
        await _h.Service.FlushOutboxAsync(Ct);
        await _h.Service.WhenIdleAsync();

        // El segundo vaciado no repite la vitrina ni consulta de nuevo (no hay más respuestas preparadas).
        Assert.Single(Requests(Showcase, HttpMethod.Put));
        Assert.Single(Requests(Posts, HttpMethod.Get));
    }

    // ---------- Cambio de cuenta y cola ----------

    private const int SharingServiceAttemptsLimit = SharingService.MaxOutboxAttempts;
}

/// <summary><c>FriendsService.SetAutoShareAsync</c>: lectura previa del servidor, contrato del PUT y cuenta esperada.</summary>
public sealed class FriendsAutoShareReviewFixesTests : IDisposable
{
    private const string PrivacyPath = "me/privacy";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsAutoShareReviewFixesTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IReadOnlyList<FakeApiHandler.ApiCall> Puts() =>
        _handler.CallsTo(PrivacyPath).Where(c => c.Method == HttpMethod.Put).ToArray();

    [Fact]
    public async Task SetAutoShareAsync_CachedAcceptsFalseServerAcceptsTrue_PutSendsServerValueForAccepts()
    {
        _handler.Route(PrivacyPath).Reply(HttpStatusCode.OK, SharingTestData.Privacy(false, false, false));
        await _service.GetPrivacyAsync(Ct);
        _handler.Route(PrivacyPath).Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, false, false))
            .Reply(HttpStatusCode.OK, SharingTestData.Privacy(true, true, false));

        var result = await _service.SetAutoShareAsync(true, null, Ct);

        Assert.True(result.IsSuccess);
        // La caché (accepts=false) no se usa: se relee el servidor justo antes del PUT.
        var calls = _handler.CallsTo(PrivacyPath);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Put }, calls.Select(c => c.Method).ToArray());
        var body = JsonDocument.Parse(Assert.Single(Puts()).Body).RootElement;
        Assert.True(body.GetProperty("acceptsFriendRequests").GetBoolean());
    }
}
