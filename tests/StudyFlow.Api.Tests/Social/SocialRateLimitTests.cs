using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Límite por cuenta de <c>POST /invitations</c> (<c>RateLimiting:Invitations</c> = 2).</summary>
public sealed class SocialRateLimitTests : SocialTestBase
{
    public SocialRateLimitTests()
        : base(new ApiFactory(settings: Limits(("RateLimiting:Invitations:PermitLimit", "2"))))
    {
    }

    [Fact]
    public async Task CreateInvitation_ExceedingLimit_Returns429ButOtherAccountIsNotAffected()
    {
        var owner = await RegisterAsync();
        var other = await RegisterAsync();
        for (var i = 0; i < 2; i++)
        {
            await CreateInvitationAsync(owner.AccessToken);
        }

        var limited = await SendAsync(HttpMethod.Post, InvitationsPath, owner.AccessToken);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"), "Falta la cabecera Retry-After.");
        await CreateInvitationAsync(other.AccessToken);
    }
}
