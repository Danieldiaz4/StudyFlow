using System.Net;
using System.Text.Json;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Actividad, perfiles de amistades, reacciones y vitrina de <see cref="SharingService"/>.</summary>
public sealed class SharingServiceFeedTests : IAsyncDisposable
{
    private const string Posts = "me/posts";
    private const string Feed = "feed";
    private const string Achievement = SharingTestData.FirstSession;
    private static readonly Guid Ana = SharingTestData.Ana;
    private static readonly Guid Bea = SharingTestData.Bea;
    private static readonly Guid Carla = SharingTestData.Carla;
    private static readonly Guid PostOfBea = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid PostOfAna = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid PostOfCarla = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private readonly SharingHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    /// <summary>Carga la primera página de la actividad con tres publicaciones: Bea, propia de Ana y Carla.</summary>
    private async Task LoadFeedAsync()
    {
        _h.Handler.Route(Feed).Reply(HttpStatusCode.OK, SharingTestData.FeedPage(null,
            SharingTestData.FeedItem(PostOfBea, Bea, "Bea"),
            SharingTestData.FeedItem(PostOfAna, Ana, "Ana", isOwn: true),
            SharingTestData.FeedItem(PostOfCarla, Carla, "Carla")));
        var loaded = await _h.Service.GetFeedAsync(cancellationToken: Ct);
        Assert.True(loaded.IsSuccess, loaded.Status.ToString());
    }

    private static Guid[] Ids(IEnumerable<ActivityItem> items) => items.Select(i => i.PostId).ToArray();

    // ---------- Actividad ----------

    [Fact]
    public async Task GetFeedAsync_NextPage_AccumulatesItemsInOrder()
    {
        _h.Handler.Route(Feed).Reply(HttpStatusCode.OK, SharingTestData.FeedPage("c1",
            SharingTestData.FeedItem(PostOfBea, Bea, "Bea"), SharingTestData.FeedItem(PostOfAna, Ana, "Ana", isOwn: true)));
        _h.Handler.Route(Feed).Reply(HttpStatusCode.OK, SharingTestData.FeedPage(null,
            SharingTestData.FeedItem(PostOfCarla, Carla, "Carla")));

        var first = await _h.Service.GetFeedAsync(cancellationToken: Ct);
        var second = await _h.Service.GetFeedAsync("c1", Ct);

        Assert.True(first.Value!.HasMore);
        Assert.Equal("c1", first.Value.NextCursor);
        Assert.Equal(new[] { PostOfBea, PostOfAna, PostOfCarla }, Ids(second.Value!.Items));
        Assert.False(second.Value.HasMore);
        Assert.Equal("?before=c1", _h.Handler.CallsTo(Feed)[1].Query);
    }

    [Fact]
    public async Task GetFeedAsync_ServerDownAfterFirstPage_ReturnsCacheMarkedFromCache()
    {
        await LoadFeedAsync();
        _h.Handler.Route(Feed).Reply(HttpStatusCode.ServiceUnavailable);

        var result = await _h.Service.GetFeedAsync(cancellationToken: Ct);

        Assert.Equal(SharingResultStatus.ServerUnavailable, result.Status);
        Assert.NotNull(result.Value);
        Assert.True(result.Value.IsFromCache);
        Assert.Equal(new[] { PostOfBea, PostOfAna, PostOfCarla }, Ids(result.Value.Items));
    }

    [Fact]
    public async Task GetFeedAsync_OwnPostWithPendingRetract_IsExcluded()
    {
        // Privacidad: una publicación propia con retirada pendiente no se muestra aunque el servidor aún la incluya.
        await _h.Db.EnqueueSocialAsync(SharingHarness.Row(PostOfAna, SocialOutboxOperation.Retract));
        _h.Handler.Route(Feed).Reply(HttpStatusCode.OK, SharingTestData.FeedPage(null,
            SharingTestData.FeedItem(PostOfBea, Bea, "Bea"),
            SharingTestData.FeedItem(PostOfAna, Ana, "Ana", isOwn: true)));

        var result = await _h.Service.GetFeedAsync(cancellationToken: Ct);

        Assert.True(result.IsSuccess, result.Status.ToString());
        Assert.Equal([PostOfBea], Ids(result.Value!.Items));
        // Leer la actividad no vacía la cola: la retirada sigue pendiente.
        Assert.Equal(SocialOutboxOperation.Retract, Assert.Single(await _h.QueueAsync()).Operation);
    }

    // ---------- Perfiles de amistades ----------

    [Fact]
    public async Task GetFriendProfileAsync_NotFound_ReturnsNotFoundAndForgetsCache()
    {
        _h.Handler.Route($"friends/{Bea:D}/profile").Reply(HttpStatusCode.OK, SharingTestData.Profile(Bea, "Bea", [], []));
        await _h.Service.GetFriendProfileAsync(Bea, Ct);
        _h.Handler.Route($"friends/{Bea:D}/profile").ReplyProblem(HttpStatusCode.NotFound, ApiErrorCodes.NotFound);

        var result = await _h.Service.GetFriendProfileAsync(Bea, Ct);
        _h.Handler.Route($"friends/{Bea:D}/profile").Reply(HttpStatusCode.ServiceUnavailable);
        var later = await _h.Service.GetFriendProfileAsync(Bea, Ct);

        Assert.Equal(SharingResultStatus.NotFound, result.Status);
        Assert.Null(result.Value);
        // Ya no hay copia que devolver: el 404 la olvidó.
        Assert.Null(later.Value);
    }

    [Fact]
    public async Task RelationshipEnded_RemovesThatPersonsPostsAndProfileFromCache()
    {
        await LoadFeedAsync();
        _h.Handler.Route($"friends/{Bea:D}/profile").Reply(HttpStatusCode.OK, SharingTestData.Profile(Bea, "Bea", [], []));
        await _h.Service.GetFriendProfileAsync(Bea, Ct);
        var raised = 0;
        _h.Service.ActivityChanged += (_, _) => raised++;

        _h.Friends.RaiseRelationshipEnded(Ana, Bea, blocked: false);

        Assert.Equal(1, raised);
        _h.Handler.Route(Feed).Reply(HttpStatusCode.ServiceUnavailable);
        var feed = await _h.Service.GetFeedAsync(cancellationToken: Ct);
        Assert.Equal(new[] { PostOfAna, PostOfCarla }, Ids(feed.Value!.Items));
        _h.Handler.Route($"friends/{Bea:D}/profile").Reply(HttpStatusCode.ServiceUnavailable);
        var profile = await _h.Service.GetFriendProfileAsync(Bea, Ct);
        Assert.Null(profile.Value);
    }

    // ---------- Reacciones ----------

    [Fact]
    public async Task ReactAsync_Type_UpdatesCachedFeedItem()
    {
        await LoadFeedAsync();
        _h.Handler.Route($"posts/{PostOfBea:D}/reaction").Reply(HttpStatusCode.OK, SharingTestData.Reactions(fire: 1, mine: "fire"));

        var result = await _h.Service.ReactAsync(PostOfBea, ReactionType.Fire, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReactionType.Fire, result.Value!.Mine);
        Assert.Equal(1, result.Value.Fire);
        _h.Handler.Route(Feed).Reply(HttpStatusCode.ServiceUnavailable);
        var feed = await _h.Service.GetFeedAsync(cancellationToken: Ct);
        var cached = feed.Value!.Items.Single(i => i.PostId == PostOfBea);
        Assert.Equal(ReactionType.Fire, cached.Reactions.Mine);
        Assert.Equal(1, cached.Reactions.Fire);
    }

    [Fact]
    public async Task ReactAsync_NullType_SendsDeleteAndClearsOwnReaction()
    {
        await LoadFeedAsync();
        _h.Handler.Route($"posts/{PostOfBea:D}/reaction").Reply(HttpStatusCode.OK, SharingTestData.Reactions());

        var result = await _h.Service.ReactAsync(PostOfBea, null, Ct);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.Mine);
        var call = Assert.Single(_h.Handler.CallsTo($"posts/{PostOfBea:D}/reaction"));
        Assert.Equal(HttpMethod.Delete, call.Method);
    }

    // ---------- Vitrina ----------

    [Fact]
    public async Task PublishShowcaseAsync_OnlySharedAchievementsAreSent()
    {
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK, SharingTestData.PostsPage(
            SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement)),
            SharingTestData.Post(SharingTestData.PostIdFor(Ana, SharingTestData.Sessions10), achievementId: SharingTestData.Sessions10)));
        await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);
        _h.Handler.Route("me/showcase").Reply(HttpStatusCode.OK, SharingTestData.Showcase(Achievement, SharingTestData.Sessions10));

        var result = await _h.Service.PublishShowcaseAsync(
            new[] { Achievement, SharingTestData.Days7, SharingTestData.Sessions10 }, Ct);

        Assert.True(result.IsSuccess);
        var body = JsonDocument.Parse(Assert.Single(_h.Handler.CallsTo("me/showcase")).Body).RootElement;
        var sent = body.GetProperty("achievementIds").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(new[] { Achievement, SharingTestData.Sessions10 }, sent);
        Assert.Equal(new[] { Achievement, SharingTestData.Sessions10 }, result.Value!.ToArray());
    }

    [Fact]
    public async Task PublishShowcaseAsync_StaleCacheSaysShared_RereadsOnceAndRetries()
    {
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK, SharingTestData.PostsPage(SharingTestData.Post(SharingTestData.PostIdFor(Ana, Achievement))));
        await _h.Service.GetMySharingStateAsync(cancellationToken: Ct);
        // Retirado desde otro dispositivo: el servidor ya no lo tiene compartido.
        _h.Handler.Route(Posts).Reply(HttpStatusCode.OK, SharingTestData.PostsPage());
        _h.Handler.Route("me/showcase").ReplyProblem(HttpStatusCode.BadRequest, ApiErrorCodes.NotShared)
            .Reply(HttpStatusCode.OK, SharingTestData.Showcase());

        var result = await _h.Service.PublishShowcaseAsync(new[] { Achievement }, Ct);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!);
        var putBodies = _h.Handler.CallsTo("me/showcase").Select(c => c.Body).ToArray();
        Assert.Equal(2, putBodies.Length);
        Assert.Equal(2, _h.Handler.CallsTo(Posts).Count);
    }
}
