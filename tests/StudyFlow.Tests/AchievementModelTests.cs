using System.Globalization;
using StudyFlow.Models;

namespace StudyFlow.Tests;

public sealed class AchievementModelTests
{
    [Fact]
    public void Catalog_KeepsIdsStoredOnDevicesAndServer()
    {
        // Los mismos que server/StudyFlow.Api/Services/AchievementIds.cs: con uno distinto, compartirlo falla.
        string[] ids =
        [
            "days-100", "days-30", "days-365", "days-7", "first-session", "hours-10", "hours-100", "hours-250", "hours-50", "hours-500",
            "return-7", "sessions-10", "sessions-100", "sessions-25", "sessions-250", "streak-3", "streak-30", "streak-7",
            "week-days-4", "weekly-goal", "weekly-goals-12", "weekly-goals-4"
        ];
        Assert.Equal(ids, AchievementCatalog.All.Select(item => item.Id).Order(StringComparer.Ordinal));
        Assert.All(AchievementCatalog.All, item => Assert.False(string.IsNullOrWhiteSpace(item.Description)));
    }

    [Fact]
    public void NormalizeAlias_OverThirtyTextElements_ThrowsOrExplicitlyTruncates()
    {
        var alias = string.Concat(Enumerable.Repeat("🙂", 31));

        Assert.Throws<ArgumentException>(() => LocalProfile.NormalizeAlias(alias));
        Assert.Equal(30, StringInfo.ParseCombiningCharacters(LocalProfile.NormalizeAlias(alias, truncate: true)).Length);
    }
}
