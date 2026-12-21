using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>Reportes: motivos, comentario, relación requerida, bloqueo del reportador y no duplicar abiertos.</summary>
public sealed class ReportsTests : SafetyTestBase
{
    [Theory]
    [InlineData(ReportReasons.Spam, null, null)]
    [InlineData(ReportReasons.Other, "  Texto de prueba  ", "Texto de prueba")]
    public async Task Post_ValidReasonWithRelation_Returns204AndStoresSnapshot(
        string reason, string? comment, string? expectedComment)
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync(displayName: "Beto");
        await BecomeFriendsAsync(ana, beto);

        var response = await ReportAsync(ana.AccessToken, new { accountId = beto.AccountId, reason, comment });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var report = Assert.Single(await ReportsAsync());
        Assert.Equal(ana.AccountId, report.ReporterId);
        Assert.Equal(beto.AccountId, report.ReportedId);
        Assert.Equal("Beto", report.ReportedDisplayName);
        Assert.Equal(reason, report.Reason);
        Assert.Equal(ReportStatus.Open, report.Status);
        Assert.Equal(expectedComment, report.Comment);
    }

    [Fact]
    public async Task Post_WithoutRelation_Returns404_ButAccountBlockedByReporterCanBeReported()
    {
        var ana = await RegisterAsync();
        var stranger = await RegisterAsync();
        var blocked = await RegisterAsync();
        await SeedBlockAsync(ana.AccountId, blocked.AccountId);

        await AssertProblemAsync(
            await ReportAsync(ana.AccessToken, new { accountId = stranger.AccountId, reason = ReportReasons.Spam }),
            HttpStatusCode.NotFound,
            "account_not_found");
        var response = await ReportAsync(
            ana.AccessToken, new { accountId = blocked.AccountId, reason = ReportReasons.Harassment });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(blocked.AccountId, Assert.Single(await ReportsAsync()).ReportedId);
    }

    [Fact]
    public async Task Post_SameOpenReportTwice_IsNotDuplicated()
    {
        var ana = await RegisterAsync();
        var beto = await RegisterAsync();
        await BecomeFriendsAsync(ana, beto);

        var first = await ReportAsync(ana.AccessToken, new { accountId = beto.AccountId, reason = ReportReasons.Spam });
        var second = await ReportAsync(ana.AccessToken, new { accountId = beto.AccountId, reason = ReportReasons.Spam });

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Single(await ReportsAsync());
    }
}
