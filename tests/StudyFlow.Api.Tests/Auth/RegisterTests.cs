using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class RegisterTests : ApiTestBase
{
    [Fact]
    public async Task Register_ValidData_Returns201WithNormalizedEmail()
    {
        var response = await PostAsync(RegisterPath, new { email = "  Ana.Lopez@Example.COM  ", password = Password, displayName = "  Ana  " });

        var body = await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.Created);
        Assert.Equal("ana.lopez@example.com", body.Email);
        Assert.Equal("Ana", body.DisplayName);
        Assert.NotEqual(Guid.Empty, body.AccountId);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(body.RefreshToken));
        Assert.True(body.AccessTokenExpiresAtUtc > Clock.GetUtcNow().UtcDateTime);
    }

    [Fact]
    public async Task Register_SameEmailWithDifferentCaseAndSpaces_Returns409EmailTaken()
    {
        await RegisterAsync("ana@example.com");

        var response = await PostAsync(RegisterPath, new { email = "  ANA@Example.com ", password = Password, displayName = "Otra" });

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "email_taken");
    }

    [Theory]
    [InlineData("email", "usuario@localhost")]
    [InlineData("email", "Juan <juan@example.com>")]
    [InlineData("password", "corta")]
    [InlineData("displayName", "Ana\u0001Lopez")]
    public async Task Register_InvalidField_Returns400WithFieldError(string field, string value)
    {
        var email = field == "email" ? value : NewEmail();
        var password = field == "password" ? value : Password;
        var displayName = field == "displayName" ? value : "Ana";

        var response = await PostAsync(RegisterPath, new { email, password, displayName });

        await AssertValidationErrorAsync(response, field);
    }
}
