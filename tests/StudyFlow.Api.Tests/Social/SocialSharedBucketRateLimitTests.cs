using System.Net;
using StudyFlow.Api.Contracts;

namespace StudyFlow.Api.Tests;

/// <summary>Cubo común <c>RateLimiting:Social</c>: lo comparten GET /friends, GET /friend-requests, accept, etc.</summary>
public sealed class SocialSharedBucketRateLimitTests : SocialTestBase
{
    public SocialSharedBucketRateLimitTests()
        : base(new ApiFactory(settings: Limits(("RateLimiting:Social:PermitLimit", "2"))))
    {
    }

    [Fact]
    public async Task SocialReads_SharedBucketExhausted_ThirdReadReturns429ForOtherEndpointsToo()
    {
        var account = await RegisterAsync();
        var other = await RegisterAsync();

        for (var i = 0; i < 3; i++)
        {
            await AssertUnauthorizedAsync(await SendAsync(HttpMethod.Get, FriendsPath), ErrorCodes.Unauthorized);
        }

        await CreateCodeAsync(account.AccessToken);
        var owner = await RegisterAsync();
        var code = await CreateCodeAsync(owner.AccessToken);
        await RedeemSuccessAsync(account.AccessToken, code);

        await GetFriendsAsync(account.AccessToken);
        await GetFriendsAsync(account.AccessToken);

        var limited = await SendAsync(HttpMethod.Get, FriendRequestsPath, account.AccessToken);
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"), "Falta la cabecera Retry-After.");

        await GetFriendsAsync(other.AccessToken);
    }
}
