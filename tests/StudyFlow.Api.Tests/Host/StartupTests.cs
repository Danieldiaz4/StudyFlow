namespace StudyFlow.Api.Tests;

public sealed class StartupTests
{
    // Clave pública de appsettings.Development.json: solo válida en Development.
    private const string DevelopmentKey = "SOLO-DESARROLLO-NO-USAR-EN-PRODUCCION-studyflow-dev-signing-key-2026";

    [Theory]
    [InlineData(null, "SigningKey")]
    [InlineData("corta-menos-de-32-bytes", "SigningKey")]
    [InlineData(DevelopmentKey, "clave pública de desarrollo")]
    [InlineData("solo-desarrollo-otra-clave-de-mas-de-32-bytes", "clave pública de desarrollo")]
    public void Production_MissingShortOrDevelopmentSigningKey_FailsToCreateHost(string? signingKey, string expectedError)
    {
        using var factory = new ApiFactory("Production", signingKey);

        var exception = Assert.ThrowsAny<Exception>(() =>
        {
            factory.CreateClient();
        });

        Assert.Contains(expectedError, exception.ToString(), StringComparison.Ordinal);
    }
}
