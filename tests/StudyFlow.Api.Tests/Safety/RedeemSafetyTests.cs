using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Canje de códigos, aceptación y listado de solicitudes con bloqueos y privacidad.</summary>
public sealed class RedeemSafetyTests : SafetyTestBase
{
    [Theory]
    [InlineData("redeemerBlockedOwner", "account_blocked")]
    [InlineData("ownerBlockedRedeemer", "blocked_by_account")]
    [InlineData("both", "account_blocked")]
    [InlineData("requestsClosed", "requests_closed")]
    public async Task Redeem_BlockedOrClosed_Returns409AndStoresNothing(string scenario, string expectedCode)
    {
        var owner = await RegisterAsync();
        var redeemer = await RegisterAsync();
        var code = await CreateCodeAsync(owner.AccessToken);
        if (scenario is "redeemerBlockedOwner" or "both")
        {
            await SeedBlockAsync(redeemer.AccountId, owner.AccountId);
        }

        if (scenario is "ownerBlockedRedeemer" or "both")
        {
            await SeedBlockAsync(owner.AccountId, redeemer.AccountId);
        }

        if (scenario == "requestsClosed")
        {
            await SetPrivacyAsync(owner.AccessToken, new { acceptsFriendRequests = false });
        }

        await AssertProblemAsync(await RedeemAsync(redeemer.AccessToken, code), HttpStatusCode.Conflict, expectedCode);
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(owner.AccountId, redeemer.AccountId));
    }

    [Fact]
    public async Task BlockAfterRequest_HidesRequestFromBothSides_AndAcceptDeletesIt()
    {
        var owner = await RegisterAsync();
        var requester = await RegisterAsync();
        var requestId = await SendRequestAsync(requester, owner);
        await SeedBlockAsync(owner.AccountId, requester.AccountId);

        Assert.Empty((await GetRequestsAsync(owner.AccessToken)).Incoming);
        Assert.Empty((await GetRequestsAsync(requester.AccessToken)).Outgoing);
        await AssertProblemAsync(
            await AcceptAsync(owner.AccessToken, requestId), HttpStatusCode.NotFound, "request_not_found");
        Assert.Equal(0, await CountFriendRequestsBetweenAsync(owner.AccountId, requester.AccountId));
        Assert.Equal(0, await CountFriendshipsBetweenAsync(owner.AccountId, requester.AccountId));
    }
}
