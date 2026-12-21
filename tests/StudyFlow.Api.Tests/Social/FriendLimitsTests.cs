using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Límites bajos de amistades (1) y de solicitudes pendientes (1) para comprobar cada 409 de límite.</summary>
public sealed class FriendLimitsTests : SocialTestBase
{
    public FriendLimitsTests()
        : base(new ApiFactory(settings: new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Friends:MaxFriends"] = "1",
            ["Friends:MaxPendingOutgoingRequests"] = "1",
            ["RateLimiting:Invitations:PermitLimit"] = "10000",
            ["RateLimiting:FriendRequests:PermitLimit"] = "10000"
        }))
    {
    }

    [Theory]
    [InlineData("senderAtFriendLimit", "friend_limit_reached")]
    [InlineData("ownerAtFriendLimit", "friend_limit_reached")]
    [InlineData("senderAtPendingLimit", "request_limit_reached")]
    public async Task Redeem_OverLimit_Returns409(string scenario, string expectedCode)
    {
        var ana = await RegisterAsync();
        var owner = await RegisterAsync();
        var other = await RegisterAsync();
        switch (scenario)
        {
            case "senderAtFriendLimit":
                await BecomeFriendsAsync(ana, other);
                break;
            case "ownerAtFriendLimit":
                await BecomeFriendsAsync(owner, other);
                break;
            case "senderAtPendingLimit":
                await RedeemSuccessAsync(ana.AccessToken, await CreateCodeAsync(other.AccessToken));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }

        var ownerCode = await CreateCodeAsync(owner.AccessToken);

        await AssertProblemAsync(await RedeemAsync(ana.AccessToken, ownerCode), HttpStatusCode.Conflict, expectedCode);
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(ana.AccountId, owner.AccountId));
    }

    [Fact]
    public async Task Accept_OwnerAtFriendLimit_Returns409AndRequestStaysPending()
    {
        var owner = await RegisterAsync();
        var ana = await RegisterAsync();
        var friend = await RegisterAsync();
        var requestId = await SendRequestAsync(ana, owner);
        await BecomeFriendsAsync(owner, friend);

        await AssertProblemAsync(
            await AcceptAsync(owner.AccessToken, requestId), HttpStatusCode.Conflict, "friend_limit_reached");
        Assert.Single((await GetRequestsAsync(owner.AccessToken)).Incoming);
        Assert.Single((await GetRequestsAsync(ana.AccessToken)).Outgoing);
        Assert.Equal(0, await CountFriendshipsBetweenAsync(ana.AccountId, owner.AccountId));
    }
}
