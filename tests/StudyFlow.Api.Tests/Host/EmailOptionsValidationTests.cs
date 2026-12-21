namespace StudyFlow.Api.Tests;

/// <summary>Validación al arrancar de la sección <c>Email</c>.</summary>
public sealed class EmailOptionsValidationTests
{
    [Fact]
    public void Startup_UnencryptedSmtpInProduction_FailsToCreateHost()
    {
        using var factory = new ApiFactory("Production", settings: new Dictionary<string, string?>
        {
            ["Email:Smtp:Host"] = "smtp.example.com",
            ["Email:Smtp:Security"] = "None",
            ["Email:FromAddress"] = "no-reply@example.com"
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("'Email:Smtp:Security' = None", exception.ToString(), StringComparison.Ordinal);
    }
}
