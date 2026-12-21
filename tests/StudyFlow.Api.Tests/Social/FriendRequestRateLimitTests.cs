using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace StudyFlow.Api.Tests;

/// <summary>Cubo por IP de <c>POST /friend-requests</c>, encadenado con el de cuenta (que queda holgado).</summary>
public sealed class FriendRequestIpRateLimitTests : SocialTestBase
{
    private const string SameClientIp = "203.0.113.10";
    private const string OtherClientIp = "198.51.100.20";

    public FriendRequestIpRateLimitTests()
        : base(new ApiFactory(settings: Limits(
            ("RateLimiting:FriendRequestsByIp:PermitLimit", "2"),
            ("ForwardedHeaders:Enabled", "true"))))
    {
    }

    [Fact]
    public async Task Redeem_TwoAccountsFromSameIp_ThirdIsLimited_ButOtherClientIsNot()
    {
        var owner = await RegisterAsync();
        var code = await CreateCodeAsync(owner.AccessToken);
        for (var i = 0; i < 2; i++)
        {
            var redeemer = await RegisterAsync();
            await ReadSuccessAsync<FriendRequestItemDto>(
                await RedeemFromAsync(SameClientIp, redeemer.AccessToken, code), HttpStatusCode.Created);
        }

        var third = await RegisterAsync();
        var limited = await RedeemFromAsync(SameClientIp, third.AccessToken, code);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"), "Falta la cabecera Retry-After.");
        var other = await RegisterAsync();
        await ReadSuccessAsync<FriendRequestItemDto>(
            await RedeemFromAsync(OtherClientIp, other.AccessToken, code), HttpStatusCode.Created);
    }

    private async Task<HttpResponseMessage> RedeemFromAsync(string forwardedFor, string accessToken, string code)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, FriendRequestsPath)
        {
            Content = JsonContent.Create(new { code })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await Client.SendAsync(request);
    }
}

/// <summary>Cubo por cuenta de <c>POST /friend-requests</c>: una cuenta limitada no arrastra a las demás.</summary>
public sealed class FriendRequestAccountRateLimitTests : SocialTestBase
{
    private const string SameClientIp = "203.0.113.30";

    public FriendRequestAccountRateLimitTests()
        : base(new ApiFactory(settings: Limits(
            ("RateLimiting:FriendRequests:PermitLimit", "1"),
            ("ForwardedHeaders:Enabled", "true"))))
    {
    }

    [Fact]
    public async Task Redeem_AccountExceedsItsLimit_OtherAccountFromSameIpIsNotLimited()
    {
        var owner = await RegisterAsync();
        var code = await CreateCodeAsync(owner.AccessToken);
        var limitedAccount = await RegisterAsync();
        var otherAccount = await RegisterAsync();

        await ReadSuccessAsync<FriendRequestItemDto>(
            await RedeemFromAsync(limitedAccount.AccessToken, code), HttpStatusCode.Created);
        await AssertProblemAsync(
            await RedeemFromAsync(limitedAccount.AccessToken, code), HttpStatusCode.TooManyRequests, "rate_limited");

        await ReadSuccessAsync<FriendRequestItemDto>(
            await RedeemFromAsync(otherAccount.AccessToken, code), HttpStatusCode.Created);
    }

    private async Task<HttpResponseMessage> RedeemFromAsync(string accessToken, string code)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, FriendRequestsPath)
        {
            Content = JsonContent.Create(new { code })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Forwarded-For", SameClientIp);
        return await Client.SendAsync(request);
    }
}
