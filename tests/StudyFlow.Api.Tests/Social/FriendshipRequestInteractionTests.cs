using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Interacción entre amistades y solicitudes pendientes de la misma pareja.</summary>
public sealed class FriendshipRequestInteractionTests : SocialTestBase
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RemoveFriend_WithPendingRequestFromEitherSide_DeletesFriendshipAndRequest(
        bool friends, bool callerSentRequest)
    {
        var caller = await RegisterAsync();
        var other = await RegisterAsync();
        if (friends)
        {
            await SeedFriendshipAsync(caller.AccountId, other.AccountId);
        }

        if (callerSentRequest)
        {
            await SeedRequestAsync(caller.AccountId, other.AccountId);
        }
        else
        {
            await SeedRequestAsync(other.AccountId, caller.AccountId);
        }

        var response = await RemoveFriendAsync(caller.AccessToken, other.AccountId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(caller.AccountId, other.AccountId));
        Assert.Equal(0, await CountFriendshipsBetweenAsync(caller.AccountId, other.AccountId));
    }

    [Fact]
    public async Task Redeem_AlreadyFriends_Returns409AndStoresNothing_ThenWorksAfterRemoval()
    {
        var caller = await RegisterAsync();
        var friend = await RegisterAsync();
        await SeedFriendshipAsync(caller.AccountId, friend.AccountId);
        var code = await CreateCodeAsync(friend.AccessToken);

        var blocked = await RedeemAsync(caller.AccessToken, code);

        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "already_friends");
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(caller.AccountId, friend.AccountId));

        var removed = await RemoveFriendAsync(caller.AccessToken, friend.AccountId);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var requestId = (await RedeemSuccessAsync(caller.AccessToken, code)).Id;
        await ReadSuccessAsync<FriendItemDto>(await AcceptAsync(friend.AccessToken, requestId), HttpStatusCode.OK);
        Assert.Equal(1, await CountFriendshipsBetweenAsync(caller.AccountId, friend.AccountId));
    }
}
