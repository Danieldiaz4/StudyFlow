using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class FriendsEndpointsTests : SocialTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Remove_FromEitherSide_Returns204AndRemovesFriendship(bool removedByFriend)
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        await BecomeFriendsAsync(ana, beto);
        var (actor, other) = removedByFriend ? (beto, ana) : (ana, beto);

        var response = await RemoveFriendAsync(actor.AccessToken, other.AccountId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty((await GetFriendsAsync(ana.AccessToken)).Friends);
        Assert.Empty((await GetFriendsAsync(beto.AccessToken)).Friends);
        Assert.Equal(0, await CountFriendshipsBetweenAsync(ana.AccountId, beto.AccountId));
    }

    [Fact]
    public async Task ThirdParty_CannotSeeOrTouchForeignFriendshipsOrRequests()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        var stranger = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        var requestId = await SendRequestAsync(carla, ana);

        Assert.Empty((await GetFriendsAsync(stranger.AccessToken)).Friends);
        var view = await GetRequestsAsync(stranger.AccessToken);
        Assert.Empty(view.Incoming);
        Assert.Empty(view.Outgoing);

        Assert.Equal(HttpStatusCode.NoContent, (await RemoveFriendAsync(stranger.AccessToken, beto.AccountId)).StatusCode);
        await AssertProblemAsync(await CancelAsync(stranger.AccessToken, requestId), HttpStatusCode.NotFound, "request_not_found");
        await AssertProblemAsync(await RejectAsync(stranger.AccessToken, requestId), HttpStatusCode.NotFound, "request_not_found");
        await AssertProblemAsync(await AcceptAsync(stranger.AccessToken, requestId), HttpStatusCode.NotFound, "request_not_found");

        Assert.Equal(1, await CountFriendshipsBetweenAsync(ana.AccountId, beto.AccountId));
        Assert.Single((await GetRequestsAsync(ana.AccessToken)).Incoming);
        Assert.Single((await GetRequestsAsync(carla.AccessToken)).Outgoing);
    }
}
