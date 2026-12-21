using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary><c>POST /auth/password-reset</c> y <c>/confirm</c>: recuperación de la contraseña con un código de 6 dígitos.</summary>
public sealed class PasswordResetTests : EmailCodesTestBase
{
    [Fact]
    public async Task RequestReset_ExistingEmail_Returns202AndQueuesHashedCode()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);

        var response = await RequestResetAsync("  " + email.ToUpperInvariant() + " ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var message = Assert.Single(Emails.To(email), m => m.Subject == ResetSubject);
        Assert.Matches(@"^\d{6}$", CapturingEmailOutbox.ExtractCode(message));
        var code = Assert.Single(await CodesOfAsync(account.AccountId), c => c.Purpose == EmailCodePurpose.PasswordReset);
        Assert.Equal(64, code.CodeHash.Length);
        Assert.Equal(code.CreatedAtUtc.AddMinutes(15), code.ExpiresAtUtc);
    }

    [Fact]
    public async Task RequestReset_UnknownEmail_Returns202AndQueuesNothing()
    {
        var response = await RequestResetAsync(NewEmail());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(Emails.Messages);
    }

    [Fact]
    public async Task ConfirmReset_CorrectCode_ChangesPasswordRevokesSessionsAndConfirmsEmail()
    {
        var email = NewEmail();
        var first = await RegisterAsync(email);
        var second = await LoginAsync(email);
        Assert.False(second.EmailConfirmed);
        await RequestResetAsync(email);

        var response = await ConfirmResetAsync(email, LastResetCode(email));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var sessions = await SessionsOfAsync(first.AccountId);
        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, s => Assert.NotNull(s.RevokedAtUtc));
        // Los dos tipos de código (también el de confirmación del alta) se borran.
        Assert.Empty(await CodesOfAsync(first.AccountId));
        await AssertUnauthorizedAsync(await RefreshAsync(first.RefreshToken), "invalid_refresh_token");
        await AssertUnauthorizedAsync(await RefreshAsync(second.RefreshToken), "invalid_refresh_token");
        await AssertUnauthorizedAsync(await SendAsync(HttpMethod.Get, MePath, first.AccessToken), "unauthorized");
        await AssertUnauthorizedAsync(await PostAsync(LoginPath, new { email, password = Password }), "invalid_credentials");
        var fresh = await LoginAsync(email, NewPassword);
        Assert.True(fresh.EmailConfirmed);
    }

    [Fact]
    public async Task ConfirmReset_CodeUsedTwice_SecondReturns400InvalidCode()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        await RequestResetAsync(email);
        var code = LastResetCode(email);
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmResetAsync(email, code)).StatusCode);

        var reused = await ConfirmResetAsync(email, code, "otra-contrasena-mas-3");

        await AssertProblemAsync(reused, HttpStatusCode.BadRequest, "invalid_code");
        await LoginAsync(email, NewPassword);
    }

    [Fact]
    public async Task ConfirmReset_ExpiredCode_Returns400InvalidCodeAndKeepsPassword()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        await RequestResetAsync(email);
        var code = LastResetCode(email);

        Clock.Advance(TimeSpan.FromMinutes(15));
        var response = await ConfirmResetAsync(email, code);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_code");
        await LoginAsync(email);
    }

    [Fact]
    public async Task ConfirmReset_LockedOutAccount_ChangesPasswordButKeepsLockout()
    {
        var email = NewEmail();
        await RegisterAsync(email);
        for (var i = 0; i < 5; i++)
        {
            await PostAsync(LoginPath, new { email, password = "contrasena-erronea" });
        }

        await RequestResetAsync(email);
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmResetAsync(email, LastResetCode(email))).StatusCode);

        await AssertUnauthorizedAsync(await PostAsync(LoginPath, new { email, password = NewPassword }), "locked_out");
        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await LoginAsync(email, NewPassword);
    }
}
