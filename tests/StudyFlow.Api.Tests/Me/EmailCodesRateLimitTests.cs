using System.Net;
using System.Net.Http.Json;

namespace StudyFlow.Api.Tests;

/// <summary>Límite por cuenta de <c>POST /me/email-confirmation</c> (<c>RateLimiting:EmailCodes</c> = 2).</summary>
public sealed class EmailCodesRateLimitTests : EmailCodesTestBase
{
    public EmailCodesRateLimitTests()
        : base(new ApiFactory(settings: new Dictionary<string, string?>
        {
            ["RateLimiting:EmailCodes:PermitLimit"] = "2",
            ["RateLimiting:EmailCodes:WindowSeconds"] = "3600"
        }))
    {
    }

    [Fact]
    public async Task RequestConfirmation_ExceedingLimit_Returns429ButOtherAccountIsNotAffected()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await RequestConfirmationAsync(ana.AccessToken)).StatusCode);
        }

        var limited = await RequestConfirmationAsync(ana.AccessToken);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.Equal(HttpStatusCode.Accepted, (await RequestConfirmationAsync(beto.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task PasswordReset_SharesCredentialsBucketByIp()
    {
        using var factory = new ApiFactory(authPermitLimit: 2);
        using var client = factory.CreateClient();

        for (var i = 0; i < 2; i++)
        {
            var ok = await client.PostAsJsonAsync(PasswordResetPath, new { email = NewEmail() }, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        }

        var limited = await client.PostAsJsonAsync(
            PasswordResetConfirmPath, new { email = NewEmail(), code = "123456", newPassword = NewPassword },
            TestContext.Current.CancellationToken);
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
    }
}
