using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

public sealed class InvitationCodeTests
{
    [Theory]
    [InlineData(" ab-cd\t23 45 ", "ABCD2345")]
    [InlineData("ABCD0FGH", null)]
    [InlineData("ABCDLFGH", null)]
    [InlineData("ABCDEFG", null)]
    public void Normalize_AcceptsCaseSpacesAndHyphens_RejectsAmbiguousCharactersAndWrongLength(string raw, string? expected)
    {
        Assert.Equal(expected, InvitationCode.Normalize(raw));
    }
}
