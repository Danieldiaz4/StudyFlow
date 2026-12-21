using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>Eliminación de cuenta: contraseña, bloqueo por intentos, borrado de datos sociales y token caducado.</summary>
public sealed class AccountDeletionTests : SafetyTestBase
{
    private const string WrongPassword = "contrasena-incorrecta-1";

    [Fact]
    public async Task Delete_FiveWrongPasswords_Returns423AndLocksOutDeletionAndLogin()
    {
        var email = $"borrado-{Guid.NewGuid():N}@example.test";
        var ana = await RegisterAsync(email);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await AssertProblemAsync(
                await DeleteAccountAsync(ana.AccessToken, WrongPassword), HttpStatusCode.BadRequest, "invalid_password");
        }

        await AssertProblemAsync(
            await DeleteAccountAsync(ana.AccessToken, WrongPassword), HttpStatusCode.Locked, "locked_out");
        await AssertProblemAsync(
            await DeleteAccountAsync(ana.AccessToken, Password), HttpStatusCode.Locked, "locked_out");
        await AssertProblemAsync(
            await PostAsync(LoginPath, new { email, password = Password }), HttpStatusCode.Unauthorized, "locked_out");
        Assert.True(await AccountExistsAsync(ana.AccountId));
    }

    [Fact]
    public async Task Delete_CorrectPassword_Returns204DeletesSocialDataAndInvalidatesToken()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var carla = await RegisterAsync(displayName: "Carla");
        var dana = await RegisterAsync(displayName: "Dana");
        var eva = await RegisterAsync(displayName: "Eva");
        await CreateInvitationAsync(ana.AccessToken);
        await BecomeFriendsAsync(ana, beto);
        await SendRequestAsync(carla, ana);
        await SendRequestAsync(ana, dana);
        await SeedBlockAsync(ana.AccountId, eva.AccountId);
        await SeedBlockAsync(eva.AccountId, ana.AccountId);
        Assert.Equal(1, await CountInvitationsAsync(ana.AccountId));
        Assert.NotEmpty(await SessionsOfAsync(ana.AccountId));

        var response = await DeleteAccountAsync(ana.AccessToken, Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(await AccountExistsAsync(ana.AccountId));
        Assert.Empty(await SessionsOfAsync(ana.AccountId));
        Assert.Equal(0, await CountInvitationsAsync(ana.AccountId));
        Assert.Equal(0, await CountFriendshipsOfAsync(ana.AccountId));
        Assert.Equal(0, await CountFriendRequestsOfAsync(ana.AccountId));
        Assert.Equal(0, await CountBlocksOfAsync(ana.AccountId));
        Assert.True(await AccountExistsAsync(beto.AccountId));
        Assert.True(await AccountExistsAsync(eva.AccountId));
        Assert.Empty((await GetFriendsAsync(beto.AccessToken)).Friends);
        await AssertUnauthorizedAsync(await SendAsync(HttpMethod.Get, MePath, ana.AccessToken), "unauthorized");
    }

    [Fact]
    public async Task Delete_ReportsAreKeptWithNullForeignKeysAndNameSnapshot()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var xavi = await RegisterAsync(displayName: "Xavi");
        await BecomeFriendsAsync(ana, xavi);
        await ReportAsync(ana.AccessToken, new { accountId = xavi.AccountId, reason = ReportReasons.Spam });
        await ReportAsync(xavi.AccessToken, new { accountId = ana.AccountId, reason = ReportReasons.Harassment });

        var response = await DeleteAccountAsync(xavi.AccessToken, Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var reports = await ReportsAsync();
        Assert.Equal(2, reports.Count);

        var fromAna = Assert.Single(reports, r => r.Reason == ReportReasons.Spam);
        Assert.Equal(ana.AccountId, fromAna.ReporterId);
        Assert.Null(fromAna.ReportedId);
        Assert.Equal("Xavi", fromAna.ReportedDisplayName);

        var fromXavi = Assert.Single(reports, r => r.Reason == ReportReasons.Harassment);
        Assert.Null(fromXavi.ReporterId);
        Assert.Equal(ana.AccountId, fromXavi.ReportedId);
        Assert.Equal("Ana", fromXavi.ReportedDisplayName);
    }
}
