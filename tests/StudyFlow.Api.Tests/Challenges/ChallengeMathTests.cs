using StudyFlow.Api.Data;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Cálculos puros de retos: periodo con cambios de hora, prorrateo de sesiones y unión de intervalos.</summary>
public sealed class ChallengeMathTests
{
    private static readonly TimeSpan SubmissionWindow = TimeSpan.FromHours(48);

    [Theory]
    [InlineData(2026, 3, 23, 167)] // Lunes 23 a lunes 30 de marzo: cambio a horario de verano el domingo 29.
    [InlineData(2026, 10, 19, 169)] // Lunes 19 a lunes 26 de octubre: vuelta a horario de invierno el domingo 25.
    public void ComputePeriod_WeekWithDstChange_LastsOneHourLessOrMore(int year, int month, int day, int expectedHours)
    {
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

        var period = ChallengeMath.ComputePeriod(new DateOnly(year, month, day), madrid, SubmissionWindow);

        Assert.Equal((double)expectedHours, (period.EndUtc - period.StartUtc).TotalHours);
        Assert.Equal(period.EndUtc + SubmissionWindow, period.SubmissionClosesUtc);
    }

    [Fact]
    public void ComputePeriod_MidnightDoesNotExist_StartsAtFirstValidHour()
    {
        // En Santiago el cambio a horario de verano es a medianoche del primer domingo de septiembre:
        // las 00:00 de ese día no existen y el reto empieza a la 01:00 local.
        var santiago = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
        var day = new DateOnly(2026, 9, 6);
        var missingMidnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        Assert.True(santiago.IsInvalidTime(missingMidnight), "Precondición: la medianoche debe no existir en esta base de zonas.");

        var period = ChallengeMath.ComputePeriod(day, santiago, SubmissionWindow);

        var localStart = TimeZoneInfo.ConvertTimeFromUtc(period.StartUtc, santiago);
        Assert.Equal(day.ToDateTime(new TimeOnly(1, 0)), localStart);
    }

    [Theory]
    [InlineData(-1800, 1800, 0)] // Termina justo al inicio: fuera.
    [InlineData(-900, 1800, 900)] // Cruza el inicio: cuenta la parte dentro.
    [InlineData(3000, 1800, 600)] // Cruza el fin: cuenta hasta el fin.
    public void CountedSeconds_AtThePeriodBorders_CountsOnlyTheInsidePart(int offsetSeconds, int durationSeconds, int expected)
    {
        var periodStart = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var periodEnd = periodStart.AddHours(1);

        var counted = ChallengeMath.CountedSeconds(
            periodStart.AddSeconds(offsetSeconds), durationSeconds, periodStart, periodEnd);

        Assert.Equal(expected, counted);
    }

    [Theory]
    [InlineData(false, ChallengeStatus.Pending)] // Inicio sin comprobar: un minuto antes sigue pendiente.
    [InlineData(true, ChallengeStatus.Active)] // Inicio ya guardado: un reloj algo atrasado no lo devuelve a pending.
    public void GetStatus_ClockSlightlyBeforeStart_PendingOnlyIfStartNotSettled(bool startSettled, ChallengeStatus expected)
    {
        var startUtc = new DateTime(2026, 5, 4, 22, 0, 0, DateTimeKind.Utc);
        var challenge = new Challenge
        {
            StartUtc = startUtc,
            EndUtc = startUtc.AddDays(7),
            SubmissionClosesUtc = startUtc.AddDays(9),
            StartSettled = startSettled
        };

        var status = ChallengeMath.GetStatus(challenge, activeAtStart: 2, startUtc.AddMinutes(-1));

        Assert.Equal(expected, status);
    }

    [Fact]
    public void UnionSeconds_OverlapsCountedOnceAndClippedToPeriod()
    {
        var periodStart = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var periodEnd = periodStart.AddHours(1);
        var sessions = new[]
        {
            new SessionInterval(periodStart, 1200), // 10:00-10:20
            new SessionInterval(periodStart.AddMinutes(10), 1200), // 10:10-10:30, solapa 10 min con la anterior
            new SessionInterval(periodStart.AddMinutes(50), 3600), // 10:50-11:50, recortada a 10:50-11:00
            new SessionInterval(periodStart.AddHours(-1), 1800) // 09:00-09:30, fuera del periodo
        };

        var union = ChallengeMath.UnionSeconds(sessions, periodStart, periodEnd);

        // [10:00,10:30] (1800 s) + [10:50,11:00] (600 s). La suma directa daría 3600 s.
        Assert.Equal(2400, union);
    }
}
