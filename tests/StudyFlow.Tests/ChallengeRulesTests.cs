using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests;

/// <summary>Reglas locales de los retos (etapa 4): título en grafemas, fecha de inicio y zona IANA, antes de llamar al servidor.</summary>
public sealed class ChallengeRulesTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(31, false)]
    public void ValidateStartDate_OutsideTomorrowToPlus30_IsRejected(int daysAhead, bool isValid)
    {
        var today = new DateOnly(2026, 11, 13);

        var error = ChallengeRules.ValidateStartDate(today.AddDays(daysAhead), today);

        Assert.Equal(isValid, error is null);
    }

    // Familia (👨‍👩‍👧): cinco code points pero un solo grafema; el servidor cuenta grafemas y así debe contar la app.
    private const string FamilyEmoji = "\U0001F468‍\U0001F469‍\U0001F467";

    [Theory]
    [InlineData(ChallengeRules.TitleMaxLength, true)]
    [InlineData(ChallengeRules.TitleMaxLength + 1, false)]
    public void ValidateTitle_CompositeEmojis_CountsGraphemesNotCodePoints(int emojiCount, bool isValid)
    {
        var title = string.Concat(Enumerable.Repeat(FamilyEmoji, emojiCount));
        Assert.True(title.Length > ChallengeRules.TitleMaxLength);

        var error = ChallengeRules.ValidateTitle(ChallengeRules.NormalizeTitle(title));

        Assert.Equal(isValid, error is null);
    }

    /// <summary>La API exige un identificador IANA de la zona del dispositivo al crear un reto.</summary>
    [Theory]
    [InlineData("Europe/Madrid", null, "Europe/Madrid")]
    [InlineData("Romance Standard Time", "ES", "Europe/Madrid")]
    [InlineData("Romance Standard Time", null, "Europe/Paris")]
    public void ToIanaId_Zone_ReturnsIanaIdentifier(string zoneId, string? region, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);

        Assert.Equal(expected, ChallengeTimeZones.ToIanaId(zone, region));
    }
}
