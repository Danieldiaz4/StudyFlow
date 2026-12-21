namespace StudyFlow.Api.Tests;

/// <summary>Actividad (<c>GET /feed</c>): visibilidad, orden, paginación con cursor y reacciones por visor.</summary>
public sealed class SharingFeedTests : SharingTestBase
{
    [Fact]
    public async Task Feed_ContainsOwnAndFriendsPosts_ButNotStrangersNorBlockedInEitherDirection()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        var dani = await RegisterAsync();
        var stranger = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(ana, carla);
        await BecomeFriendsAsync(dani, ana);
        var own = await PublishAchievementAsync(ana, "first-session");
        var friend = await PublishAchievementAsync(beto, "sessions-10");
        await PublishAchievementAsync(carla, "days-7");
        await PublishAchievementAsync(dani, "streak-3");
        await PublishAchievementAsync(stranger, "hours-10");
        await SeedBlockAsync(ana.AccountId, carla.AccountId);
        await SeedBlockAsync(dani.AccountId, ana.AccountId);

        var feed = await GetFeedAsync(ana.AccessToken);

        Assert.Equal(new HashSet<Guid> { own.Id, friend.Id }, feed.Items.Select(i => i.Id).ToHashSet());
        Assert.Null(feed.NextCursor);
    }

    [Fact]
    public async Task Feed_PaginatesNewestFirstWithoutDuplicatesOrGaps()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        // Un logro solo puede publicarse una vez por cuenta: 8 para Ana y 4 para Beto.
        string[] anaAchievements = ["first-session", "sessions-10", "sessions-25", "days-7", "days-30", "week-days-4", "streak-3", "weekly-goal"];
        string[] betoAchievements = ["return-7", "hours-10", "hours-50", "hours-100"];
        var published = new List<Guid>();
        // Tres publicaciones por ronda con el mismo instante (desempate por Id) y avance entre rondas.
        for (var round = 0; round < 4; round++)
        {
            published.Add((await PublishAchievementAsync(ana, anaAchievements[round * 2])).Id);
            published.Add((await PublishAchievementAsync(beto, betoAchievements[round])).Id);
            published.Add((await PublishAchievementAsync(ana, anaAchievements[round * 2 + 1])).Id);
            Clock.Advance(TimeSpan.FromMinutes(2));
        }

        var seen = new List<FeedItemDto>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var query = "?limit=3" + (cursor is null ? string.Empty : $"&before={Uri.EscapeDataString(cursor)}");
            var response = await GetFeedAsync(ana.AccessToken, query);
            Assert.True(response.Items.Count <= 3);
            seen.AddRange(response.Items);
            cursor = response.NextCursor;
            if (cursor is null)
            {
                break;
            }
        }

        Assert.Null(cursor);
        Assert.Equal(published.Count, seen.Count);
        Assert.Equal(published.ToHashSet(), seen.Select(i => i.Id).ToHashSet());
        for (var i = 1; i < seen.Count; i++)
        {
            Assert.True(seen[i - 1].CreatedAtUtc >= seen[i].CreatedAtUtc, "La actividad no va de más reciente a más antigua.");
        }
    }

    [Fact]
    public async Task Feed_ItemsCarryAuthorOwnFlagAndReactionsPerViewer()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var carla = await RegisterAsync(displayName: "Carla");
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(beto, carla);
        var own = await PublishAchievementAsync(ana, "first-session");
        var fromBeto = await PublishAchievementAsync(beto, "sessions-10");
        await ReactAsync(ana, fromBeto.Id, "fire");
        await ReactAsync(carla, fromBeto.Id, "applause");

        var anaFeed = await GetFeedAsync(ana.AccessToken);
        var carlaFeed = await GetFeedAsync(carla.AccessToken);

        var ownItem = anaFeed.Items.Single(i => i.Id == own.Id);
        Assert.True(ownItem.IsOwn);
        Assert.Equal(ana.AccountId, ownItem.Author.AccountId);
        Assert.Equal("Ana", ownItem.Author.DisplayName);

        var betoItemForAna = anaFeed.Items.Single(i => i.Id == fromBeto.Id);
        Assert.False(betoItemForAna.IsOwn);
        Assert.Equal(beto.AccountId, betoItemForAna.Author.AccountId);
        Assert.Equal(new ReactionSummaryDto(1, 0, 1, 0, "fire"), betoItemForAna.Reactions);

        var betoItemForCarla = carlaFeed.Items.Single(i => i.Id == fromBeto.Id);
        Assert.Equal(new ReactionSummaryDto(1, 0, 1, 0, "applause"), betoItemForCarla.Reactions);
    }
}
