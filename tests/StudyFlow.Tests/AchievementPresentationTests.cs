using StudyFlow.Models;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Fecha de reconocimiento y etiquetas de progreso de cada logro.</summary>
public sealed class AchievementPresentationTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 10, 0, 0, DateTimeKind.Utc);

    private static AchievementItem Item(string id, double current, bool unlocked = false) =>
        new(new AchievementProgress(AchievementCatalog.Find(id)!, current,
            unlocked ? new AchievementUnlock { AchievementId = id, RecognizedAtUtc = Now, IsHistorical = true } : null), featured: false);

    [Fact]
    public void Recognition_UsesZoneOfTimeProviderNotProcessZone()
    {
        // 23:30 UTC del 13 de noviembre es el 14 en UTC+2: la fecha mostrada depende de la zona del reloj inyectado.
        var item = new AchievementItem(
            new AchievementProgress(AchievementCatalog.Find("first-session")!, 1,
                new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = new DateTime(2026, 11, 13, 23, 30, 0, DateTimeKind.Utc) }),
            featured: false, new ZonedTime(TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2")));

        Assert.Equal("Reconocido el 14 de noviembre de 2026", item.Recognition);
    }

    private sealed class ZonedTime(TimeZoneInfo zone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => zone;
    }

    // ===================== Progreso de cada logro =====================

    [Fact]
    public void ProgressLabel_HoursAchievement_TruncatesToWholeMinutes()
    {
        // 35 999 s son 599 min y 59 s: no llega a 10 h y no se redondea a 600 min.
        Assert.Equal("9 h 59 min de 10 h", Item("hours-10", current: 35999).ProgressLabel);
    }

    [Fact]
    public void ProgressLabel_UnlockedHoursAchievementAfterDeletion_ShowsComplete()
    {
        // Un logro ya ganado se muestra completo aunque el progreso actual sea 0.
        Assert.Equal("10 h de 10 h", Item("hours-10", current: 0, unlocked: true).ProgressLabel);
    }

    [Fact]
    public void ProgressLabel_UnlockedAboveTarget_ShowsTarget()
    {
        // Con 11 sesiones, el logro de la primera mostraba «11 de 1».
        Assert.Equal("1 de 1", Item("first-session", current: 11, unlocked: true).ProgressLabel);
    }
}
