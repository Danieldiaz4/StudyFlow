using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class LoginTests : ApiTestBase
{
    [Fact]
    public async Task Login_CorrectCredentials_Returns200WithTokens()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var body = await LoginAsync(email.ToUpperInvariant(), deviceName: "PC");

        Assert.Equal(email, body.Email);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(body.RefreshToken));
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_ReturnSameStatusCodeAndTitle()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var wrongPassword = await PostAsync(LoginPath, new { email, password = "otra-contrasena-1" });
        var unknownEmail = await PostAsync(LoginPath, new { email = NewEmail(), password = "otra-contrasena-1" });

        var a = await AssertProblemAsync(wrongPassword, HttpStatusCode.Unauthorized, "invalid_credentials");
        var b = await AssertProblemAsync(unknownEmail, HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Equal(a.GetProperty("title").GetString(), b.GetProperty("title").GetString());
    }
}
