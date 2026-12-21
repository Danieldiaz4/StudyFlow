using Microsoft.Extensions.Configuration;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Tests;

/// <summary>Decisión de <see cref="ForwardedHeadersSettings.Resolve"/> sin levantar el host.</summary>
public sealed class ForwardedHeadersResolveTests
{
    [Theory]
    [InlineData(null, null, ForwardedHeadersDecision.DefaultDisabled)]
    [InlineData("studyflow", null, ForwardedHeadersDecision.AppServiceDetected)]
    [InlineData("studyflow", "false", ForwardedHeadersDecision.Explicit)]
    public void Resolve_SiteNameAndExplicitSetting_ReturnsExpectedDecision(
        string? siteName, string? enabled, ForwardedHeadersDecision expected)
    {
        var values = new Dictionary<string, string?>();
        if (siteName is not null)
        {
            values[ForwardedHeadersSettings.AppServiceSiteNameKey] = siteName;
        }

        if (enabled is not null)
        {
            values[ForwardedHeadersSettings.EnabledKey] = enabled;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        Assert.Equal(expected, ForwardedHeadersSettings.Resolve(configuration));
    }
}
