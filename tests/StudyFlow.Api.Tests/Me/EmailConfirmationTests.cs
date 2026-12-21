using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Confirmación opcional del correo: alta, <c>POST /me/email-confirmation</c> y <c>/confirm</c>.</summary>
public sealed class EmailConfirmationTests : EmailCodesTestBase
{
    [Fact]
    public async Task ConfirmEmail_SignUpCode_Returns200AndConfirmsEverywhere()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);

        var response = await ConfirmEmailAsync(account.AccessToken, LastConfirmationCode(email));

        var me = await ReadSuccessAsync<MeDto>(response, HttpStatusCode.OK);
        Assert.True(me.EmailConfirmed);
        Assert.Equal(account.AccountId, me.AccountId);
        var get = await ReadSuccessAsync<MeDto>(await SendAsync(HttpMethod.Get, MePath, account.AccessToken), HttpStatusCode.OK);
        Assert.True(get.EmailConfirmed);
        Assert.True((await LoginAsync(email)).EmailConfirmed);
        Assert.True((await RefreshSuccessAsync(account.RefreshToken)).EmailConfirmed);
        Assert.Empty(await CodesOfAsync(account.AccountId));
    }

    [Fact]
    public async Task ConfirmEmail_FiveWrongAttempts_KeepsRowButCodeIsUnusable()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        var code = LastConfirmationCode(email);

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(
                await ConfirmEmailAsync(account.AccessToken, OtherCode(code)), HttpStatusCode.BadRequest, "invalid_code");
        }

        var row = Assert.Single(await CodesOfAsync(account.AccountId));
        Assert.Equal(5, row.FailedAttempts);
        Assert.Equal(5, row.WindowFailedAttempts);
        await AssertProblemAsync(await ConfirmEmailAsync(account.AccessToken, code), HttpStatusCode.BadRequest, "invalid_code");
    }

    [Fact]
    public async Task ConfirmEmail_ResetCode_IsNotAConfirmationCode()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        await RequestResetAsync(email);

        var response = await ConfirmEmailAsync(account.AccessToken, LastResetCode(email));

        // Salvo coincidencia (1 entre un millón) con el código del alta.
        if (LastResetCode(email) != LastConfirmationCode(email))
        {
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_code");
        }
    }

    [Fact]
    public async Task DeleteAccount_WithPendingCodes_DeletesThem()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        await RequestResetAsync(email);
        Assert.Equal(2, (await CodesOfAsync(account.AccountId)).Count);

        var response = await SendAsync(HttpMethod.Post, "/api/v1/me/delete", account.AccessToken, new { password = Password });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await CodesOfAsync(account.AccountId));
    }
}
