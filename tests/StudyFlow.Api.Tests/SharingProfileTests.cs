using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Perfil de una amistad (<c>GET /friends/{accountId}/profile</c>): vitrina, logros y visibilidad.</summary>
public sealed class SharingProfileTests : SharingTestBase
{
    [Fact]
    public async Task FriendProfile_Friend_ReturnsShowcaseInPositionOrderAndAchievementsWithoutEmail()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        await BecomeFriendsAsync(ana, beto);
        var first = await PublishAchievementAsync(beto, "first-session");
        var sessions = await PublishAchievementAsync(beto, "sessions-10");
        var hours = await PublishAchievementAsync(beto, "hours-10");
        await PublishWeeklyGoalAsync(beto, CurrentWeek);
        await ReadSuccessAsync<ShowcaseDto>(
            await SetShowcaseAsync(beto.AccessToken, new { achievementIds = new[] { "hours-10", "first-session" } }),
            HttpStatusCode.OK);

        var response = await GetProfileAsync(ana.AccessToken, beto.AccountId);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var profile = await ReadSuccessAsync<FriendProfileDto>(response, HttpStatusCode.OK);

        Assert.Equal(beto.AccountId, profile.AccountId);
        Assert.Equal("Beto", profile.DisplayName);
        Assert.Equal(new[] { hours.Id, first.Id }, profile.Showcase.Select(p => p.Id).ToArray());
        Assert.Equal(
            new HashSet<Guid> { first.Id, sessions.Id, hours.Id },
            profile.Achievements.Select(p => p.Id).ToHashSet());
        Assert.All(profile.Achievements, p => Assert.Equal("achievement", p.Kind));
        AssertNoEmail(body, beto.Email);
        AssertNoEmail(body, ana.Email);
    }

    [Theory]
    [InlineData("stranger")]
    [InlineData("pendingRequest")]
    [InlineData("blockedByViewer")]
    [InlineData("blockedViewer")]
    public async Task FriendProfile_WithoutVisibleFriendship_Returns404NotFound(string relation)
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await PublishAchievementAsync(beto, "first-session");
        switch (relation)
        {
            case "stranger":
                break;
            case "pendingRequest":
                await SendRequestAsync(ana, beto);
                break;
            case "blockedByViewer":
                await BecomeFriendsAsync(ana, beto);
                await SeedBlockAsync(ana.AccountId, beto.AccountId);
                break;
            case "blockedViewer":
                await BecomeFriendsAsync(ana, beto);
                await SeedBlockAsync(beto.AccountId, ana.AccountId);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(relation), relation, null);
        }

        await AssertProblemAsync(
            await GetProfileAsync(ana.AccessToken, beto.AccountId), HttpStatusCode.NotFound, "not_found");
    }
}
