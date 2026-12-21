using System.Globalization;
using StudyFlow.Models;

namespace StudyFlow.Tests;

public sealed class AchievementModelTests
{
    [Fact]
    public void Catalog_HasTwelveStableUniqueDefinitions()
    {
        Assert.Equal(12, AchievementCatalog.All.Count);
        Assert.Equal(12, AchievementCatalog.All.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(AchievementCatalog.All, item => Assert.False(string.IsNullOrWhiteSpace(item.Description)));
        Assert.All(AchievementCatalog.All, item => Assert.True(AchievementCatalog.IsKnown(item.Id)));
    }

    [Fact]
    public void NormalizeAlias_OverThirtyTextElements_ThrowsOrExplicitlyTruncates()
    {
        var alias = string.Concat(Enumerable.Repeat("🙂", 31));

        Assert.Throws<ArgumentException>(() => LocalProfile.NormalizeAlias(alias));
        Assert.Equal(30, StringInfo.ParseCombiningCharacters(LocalProfile.NormalizeAlias(alias, truncate: true)).Length);
    }
}
