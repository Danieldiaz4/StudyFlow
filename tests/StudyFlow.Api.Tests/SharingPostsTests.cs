using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Publicaciones (<c>POST/GET/DELETE /me/posts</c>) y vitrina (<c>PUT /me/showcase</c>).</summary>
public sealed class SharingPostsTests : SharingTestBase
{
    // ---------- POST /me/posts ----------

    [Fact]
    public async Task CreatePost_AchievementAndWeeklyGoal_Return201WithTheirFields()
    {
        var ana = await RegisterAsync();
        var id = Guid.NewGuid();

        var achievement = await ReadSuccessAsync<PostDto>(
            await PostAchievementAsync(ana.AccessToken, id, "weekly-goals-12"), HttpStatusCode.Created);
        var goal = await ReadSuccessAsync<PostDto>(
            await PostWeeklyGoalAsync(ana.AccessToken, Guid.NewGuid(), CurrentWeek, 180), HttpStatusCode.Created);

        Assert.Equal(id, achievement.Id);
        Assert.Equal("achievement", achievement.Kind);
        Assert.Equal("weekly-goals-12", achievement.AchievementId);
        Assert.Null(achievement.WeekStart);
        Assert.Null(achievement.GoalMinutes);
        Assert.Equal("weekly_goal", goal.Kind);
        Assert.Null(goal.AchievementId);
        Assert.Equal(CurrentWeek, goal.WeekStart);
        Assert.Equal(180, goal.GoalMinutes);
        Assert.Equal(2, await CountPostsOfAsync(ana.AccountId));
    }

    [Theory]
    [InlineData("sameId")]
    [InlineData("sameAchievementOtherId")]
    [InlineData("sameWeekOtherId")]
    public async Task CreatePost_Repeated_Returns200WithExistingPostWithoutDuplicating(string scenario)
    {
        var ana = await RegisterAsync();
        var first = Guid.NewGuid();
        var isGoal = scenario == "sameWeekOtherId";
        var retryId = scenario == "sameId" ? first : Guid.NewGuid();
        await ReadSuccessAsync<PostDto>(
            isGoal
                ? await PostWeeklyGoalAsync(ana.AccessToken, first, CurrentWeek, 120)
                : await PostAchievementAsync(ana.AccessToken, first, "streak-3"),
            HttpStatusCode.Created);

        var again = await ReadSuccessAsync<PostDto>(
            isGoal
                ? await PostWeeklyGoalAsync(ana.AccessToken, retryId, CurrentWeek, 60)
                : await PostAchievementAsync(ana.AccessToken, retryId, "streak-3"),
            HttpStatusCode.OK);

        Assert.Equal(first, again.Id);
        Assert.Equal(1, await CountPostsOfAsync(ana.AccountId));
        if (isGoal)
        {
            Assert.Equal(120, again.GoalMinutes);
        }
    }

    [Fact]
    public async Task CreatePost_IdOwnedByOtherAccount_Returns409Conflict()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var id = Guid.NewGuid();
        await ReadSuccessAsync<PostDto>(await PostAchievementAsync(beto.AccessToken, id, "days-7"), HttpStatusCode.Created);

        await AssertProblemAsync(
            await PostAchievementAsync(ana.AccessToken, id, "days-7"), HttpStatusCode.Conflict, "conflict");

        Assert.Equal(0, await CountPostsOfAsync(ana.AccountId));
        Assert.Equal(1, await CountPostsOfAsync(beto.AccountId));
    }

    [Fact]
    public async Task CreatePost_OccurredAtInTheFuture_Returns201ClampedToNow()
    {
        var ana = await RegisterAsync();

        var post = await ReadSuccessAsync<PostDto>(
            await PostAchievementAsync(ana.AccessToken, Guid.NewGuid(), occurredAtUtc: Now.AddDays(3)),
            HttpStatusCode.Created);

        Assert.Equal(Now, post.OccurredAtUtc.UtcDateTime);
    }

    // ---------- GET /me/posts ----------

    [Fact]
    public async Task GetMyPosts_ReturnsNewestFirst_AndKindFilterReturnsOnlyThatKind()
    {
        var ana = await RegisterAsync();
        var first = await PublishAchievementAsync(ana, "first-session");
        Clock.Advance(TimeSpan.FromMinutes(1));
        var goal = await PublishWeeklyGoalAsync(ana, CurrentWeek);
        Clock.Advance(TimeSpan.FromMinutes(1));
        var last = await PublishAchievementAsync(ana, "hours-10");

        var all = await ReadSuccessAsync<PostsDto>(await GetMyPostsAsync(ana.AccessToken), HttpStatusCode.OK);
        var goals = await ReadSuccessAsync<PostsDto>(
            await GetMyPostsAsync(ana.AccessToken, "?kind=weekly_goal"), HttpStatusCode.OK);

        Assert.Equal(new[] { last.Id, goal.Id, first.Id }, all.Items.Select(p => p.Id).ToArray());
        Assert.Equal(new[] { goal.Id }, goals.Items.Select(p => p.Id).ToArray());
    }

    // ---------- DELETE /me/posts/{id} ----------

    [Fact]
    public async Task DeletePost_OwnPost_RemovesItWithItsReactionsAndShowcaseEntryOnly_AndRepeatReturns204()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        var achievement = await PublishAchievementAsync(ana, "first-session");
        var other = await PublishAchievementAsync(ana, "sessions-10");
        await ReactAsync(beto, achievement.Id, "applause");
        await ReactAsync(beto, other.Id, "cheer");
        await ReadSuccessAsync<ShowcaseDto>(
            await SetShowcaseAsync(ana.AccessToken, new { achievementIds = new[] { "first-session", "sessions-10" } }),
            HttpStatusCode.OK);

        var first = await DeletePostAsync(ana.AccessToken, achievement.Id);
        var second = await DeletePostAsync(ana.AccessToken, achievement.Id);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.False(await PostExistsAsync(achievement.Id));
        Assert.Equal(0, await CountReactionsOnAsync(achievement.Id));
        Assert.Equal(1, await CountReactionsOnAsync(other.Id));
        Assert.Equal(new[] { "sessions-10" }, await ShowcaseOfAsync(ana.AccountId));
    }

    [Fact]
    public async Task DeletePost_OtherAccountsPost_Returns204AndKeepsIt()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var post = await PublishAchievementAsync(beto, "first-session");

        var response = await DeletePostAsync(ana.AccessToken, post.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(await PostExistsAsync(post.Id));
    }

    // ---------- PUT /me/showcase ----------

    [Fact]
    public async Task SetShowcase_PartlyNotShared_Returns400NotSharedAndKeepsPreviousShowcase()
    {
        var ana = await RegisterAsync();
        await PublishAchievementAsync(ana, "first-session");
        await SetShowcaseAsync(ana.AccessToken, new { achievementIds = new[] { "first-session" } });

        await AssertProblemAsync(
            await SetShowcaseAsync(ana.AccessToken, new { achievementIds = new[] { "first-session", "sessions-10" } }),
            HttpStatusCode.BadRequest,
            "not_shared");
        Assert.Equal(new[] { "first-session" }, await ShowcaseOfAsync(ana.AccountId));
    }
}
