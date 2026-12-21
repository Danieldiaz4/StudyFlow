using System.Net;
using System.Security.Cryptography;
using System.Text;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

public sealed class InvitationEndpointsTests : SocialTestBase
{
    [Fact]
    public async Task Create_ReturnsSevenDayCode_StoresOnlyItsHash_AndSecondCallInvalidatesTheFirst()
    {
        var owner = await RegisterAsync();
        var redeemer = await RegisterAsync();

        var first = await CreateInvitationAsync(owner.AccessToken);
        var second = await CreateInvitationAsync(owner.AccessToken);

        Assert.Equal(InvitationCode.Length, second.Code.Length);
        Assert.All(second.Code, c => Assert.Contains(c, InvitationCode.Alphabet));
        Assert.Equal(Clock.GetUtcNow().UtcDateTime.AddDays(7), second.ExpiresAtUtc.UtcDateTime);
        Assert.NotEqual(first.Code, second.Code);
        Assert.Equal(1, await CountInvitationsAsync(owner.AccountId));
        var stored = await FindInvitationAsync(owner.AccountId);
        Assert.NotNull(stored);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(second.Code)), stored.CodeHash);

        await AssertProblemAsync(
            await RedeemAsync(redeemer.AccessToken, first.Code), HttpStatusCode.NotFound, "invitation_invalid");
        await RedeemSuccessAsync(redeemer.AccessToken, second.Code);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public async Task Current_AroundSevenDayExpiry_ReportsWhetherCodeIsActive(int secondsFromExpiry, bool expectedActive)
    {
        var email = NewEmail();
        await RegisterAsync(email);
        var owner = await LoginAsync(email);
        await CreateInvitationAsync(owner.AccessToken);

        Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(secondsFromExpiry));
        var renewed = await LoginAsync(email);

        var status = await GetCurrentInvitationAsync(renewed.AccessToken);
        Assert.Equal(expectedActive, status.Active);
        Assert.Equal(expectedActive, status.ExpiresAtUtc is not null);
    }

    [Theory]
    [InlineData("POST", "/api/v1/invitations")]
    [InlineData("GET", "/api/v1/friend-requests")]
    [InlineData("DELETE", "/api/v1/friends/00000000-0000-0000-0000-000000000001")]
    public async Task SocialEndpoints_WithoutToken_Return401Unauthorized(string method, string path)
    {
        var response = await SendAsync(new HttpMethod(method), path);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }
}
