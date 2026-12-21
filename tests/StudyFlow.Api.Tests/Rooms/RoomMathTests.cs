using StudyFlow.Api.Contracts;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Cálculos puros de las salas: fases, fin por plan cumplido, caducidades y vigencia del código.</summary>
public sealed class RoomMathTests
{
    private static readonly DateTime Origin = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
    private static readonly RoomLifetimes Lifetimes = RoomLifetimes.From(new RoomsOptions());
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromHours(24);

    private static RoomRunSpan Closed(DateTime start, DateTime end) => new(start, end);

    // ---------- Fases ----------

    [Theory]
    [InlineData(1500, RoomPhaseKind.Break, 1, 300)] // Límite exacto estudio→descanso: ya es descanso.
    [InlineData(1800, RoomPhaseKind.Study, 2, 1500)] // Límite exacto descanso→bloque siguiente.
    [InlineData(5100, RoomPhaseKind.None, 0, 0)] // El último bloque no tiene descanso: a los 85 min termina.
    public void GetPhase_ThreeBlocks_SwitchesExactlyAtBoundaries(
        int elapsedSeconds, RoomPhaseKind expectedKind, int expectedBlock, int expectedRemaining)
    {
        var plan = new RoomPlan(StudyMinutes: 25, BreakMinutes: 5, Blocks: 3);

        var phase = RoomMath.GetPhase(plan, RoomStatus.Running, TimeSpan.FromSeconds(elapsedSeconds));

        Assert.Equal(expectedKind, phase.Kind);
        Assert.Equal(expectedBlock, phase.Block);
        Assert.Equal(expectedRemaining, phase.RemainingSeconds);
        Assert.Equal(elapsedSeconds, phase.RoomElapsedSeconds);
        Assert.Equal(85 * 60, phase.TotalSeconds);
    }

    // ---------- Fin por plan cumplido y caducidades ----------

    [Fact]
    public void GetDerivedEnd_PlanCompletedDuringPause_EndsAtExactInstantNotWhenQueried()
    {
        // Plan 25/5/2 = 55 min. Primer tramo de 20 min; pausa de 10 min; segundo tramo de 40 min.
        var plan = new RoomPlan(25, 5, 2);
        var runs = new[]
        {
            Closed(Origin, Origin.AddMinutes(20)),
            Closed(Origin.AddMinutes(30), Origin.AddMinutes(70))
        };

        var beforeCompletion = RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, Origin.AddMinutes(64));
        var lateQuery = RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, Origin.AddMinutes(200));

        // 20 min del primer tramo + 35 min del segundo = 55 min de sala, a los 30 + 35 = 65 min.
        Assert.Null(beforeCompletion);
        Assert.Equal(new RoomEnd(Origin.AddMinutes(65), RoomEndReasons.Completed), lateQuery);
    }

    [Fact]
    public void GetDerivedEnd_PausedFor30MinutesInARow_ExpiresAtThePauseStartPlus30()
    {
        var plan = new RoomPlan(25, 5, 2);
        var runs = new[] { Closed(Origin, Origin.AddMinutes(10)) };

        Assert.Null(RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, Origin.AddMinutes(39).AddSeconds(59)));
        Assert.Equal(
            new RoomEnd(Origin.AddMinutes(40), RoomEndReasons.Expired),
            RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, Origin.AddMinutes(40)));
    }

    [Fact]
    public void GetDerivedEnd_RunningWithPausesNeverCompletes_CapEndsSixHoursAfterStart()
    {
        // Iniciada a las 10 h con seis tramos de 30 min separados por pausas de 30 min: 180 min de sala (< 210 del plan).
        // El tope de 6 h cuenta desde el inicio, en tiempo de pared, y no desde la última pausa.
        var plan = new RoomPlan(90, 30, 2);
        var start = Origin.AddHours(10);
        var runs = Enumerable.Range(0, 6)
            .Select(i => Closed(start.AddHours(i), start.AddHours(i).AddMinutes(30)))
            .ToList();

        Assert.Null(RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, start.AddHours(6).AddSeconds(-1)));
        Assert.Equal(
            new RoomEnd(start.AddHours(6), RoomEndReasons.Expired),
            RoomMath.GetDerivedEnd(plan, Origin, runs, Lifetimes, start.AddHours(6)));
    }

    // ---------- Vigencia del código ----------

    [Theory]
    [InlineData(0, 24)] // Creado sin más: 24 h.
    [InlineData(20, 30)] // Regenerado a las 20 h: tope en creación + 30 h (último fin posible de la sala).
    public void CodeExpiresAt_NeverPassesLatestPossibleEnd(int regeneratedAfterHours, int expectedHoursFromCreation)
    {
        var expires = RoomMath.CodeExpiresAt(
            Origin.AddHours(regeneratedAfterHours), Origin, CodeLifetime, Lifetimes);

        Assert.Equal(Origin.AddHours(expectedHoursFromCreation), expires);
    }
}
