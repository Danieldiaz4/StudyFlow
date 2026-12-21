using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>El nombre visible necesita al menos un carácter visible; los invisibles intercalados se conservan.</summary>
public sealed class DisplayNameTests : ApiTestBase
{
    [Theory]
    [InlineData("​", false)]
    [InlineData("ㅤ", false)]
    [InlineData("Ana​López", true)]
    [InlineData("❤️ Ana", true)]
    public async Task Register_DisplayName_RequiresAVisibleCharacter(string displayName, bool valid)
    {
        var response = await PostAsync(RegisterPath, new { email = NewEmail(), password = Password, displayName });

        if (valid)
        {
            var body = await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.Created);
            Assert.Equal(displayName, body.DisplayName);
        }
        else
        {
            await AssertValidationErrorAsync(response, "displayName");
        }
    }
}
