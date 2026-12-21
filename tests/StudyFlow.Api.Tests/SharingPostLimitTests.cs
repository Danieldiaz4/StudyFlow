using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Límite de publicaciones por cuenta: <c>Sharing:MaxPostsPerAccount = 2</c>.</summary>
public sealed class SharingPostLimitTests : SharingTestBase
{
    public SharingPostLimitTests()
        : base(new ApiFactory(settings: Limits(("Sharing:MaxPostsPerAccount", "2"))))
    {
    }

    [Fact]
    public async Task CreatePost_OverPerAccountLimit_Returns409_ButRetryOfExistingIdAndOtherAccountsStillWork()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var first = Guid.NewGuid();
        await ReadSuccessAsync<PostDto>(await PostAchievementAsync(ana.AccessToken, first, "first-session"), HttpStatusCode.Created);
        await PublishAchievementAsync(ana, "sessions-10");

        await AssertProblemAsync(
            await PostAchievementAsync(ana.AccessToken, Guid.NewGuid(), "days-7"),
            HttpStatusCode.Conflict,
            "post_limit");
        var again = await ReadSuccessAsync<PostDto>(
            await PostAchievementAsync(ana.AccessToken, first, "first-session"), HttpStatusCode.OK);
        var betoPost = await PublishAchievementAsync(beto, "first-session");

        Assert.Equal(first, again.Id);
        Assert.Equal(2, await CountPostsOfAsync(ana.AccountId));
        Assert.Equal("first-session", betoPost.AchievementId);
    }
}
