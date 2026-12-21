using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>Límite por cuenta de <c>POST /reports</c> (<c>RateLimiting:Reports</c> = 2).</summary>
public sealed class ReportRateLimitTests : SafetyTestBase
{
    public ReportRateLimitTests()
        : base(new ApiFactory(settings: Limits(("RateLimiting:Reports:PermitLimit", "2"))))
    {
    }

    [Fact]
    public async Task Post_ExceedingLimit_Returns429ButOtherReporterIsNotAffected()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        var carla = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);
        await BecomeFriendsAsync(carla, beto);
        var body = new { accountId = beto.AccountId, reason = ReportReasons.Spam };

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(ana.AccessToken, body)).StatusCode);
        }

        var limited = await ReportAsync(ana.AccessToken, body);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"), "Falta la cabecera Retry-After.");
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await ReportAsync(carla.AccessToken, new { accountId = beto.AccountId, reason = ReportReasons.Spam })).StatusCode);
    }
}
