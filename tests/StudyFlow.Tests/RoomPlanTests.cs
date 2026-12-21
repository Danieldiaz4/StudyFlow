using StudyFlow.Models;

namespace StudyFlow.Tests;

/// <summary>Plan de sala: validación, fases, proyección sobre los tramos, tiempo estudiado y uniones de intervalos.</summary>
public sealed class RoomPlanTests
{
    private static readonly DateTime T = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

    private static RoomInterval Closed(int startMin, int endMin) => new(T.AddMinutes(startMin), T.AddMinutes(endMin));

    private static RoomInterval Open(int startMin) => new(T.AddMinutes(startMin), null);

    [Theory]
    [InlineData(70, 15, 3, null)]                    // 240 min: el límite exacto.
    [InlineData(69, 17, 3, RoomFields.Total)]        // 241 min: campos válidos, total excedido.
    [InlineData(4, 5, 2, RoomFields.StudyMinutes)]
    [InlineData(25, 5, 9, RoomFields.Blocks)]
    public void Validate_Plan_ReportsOnlyTheFailingField(int study, int rest, int blocks, string? field)
    {
        var errors = RoomPlan.Validate(study, rest, blocks);

        if (field is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.Contains(field, errors.Keys);
            Assert.False(RoomPlan.IsValid(study, rest, blocks));
        }
    }

    [Fact]
    public void GetPhase_ElapsedAtBoundaries_SwitchesStudyBreakAndBlock()
    {
        var plan = new RoomPlan(25, 5, 2);

        var study = plan.GetPhase(TimeSpan.Zero);
        var breakAt25 = plan.GetPhase(TimeSpan.FromMinutes(25));
        var nextBlockAt30 = plan.GetPhase(TimeSpan.FromMinutes(30));
        var completed = plan.GetPhase(TimeSpan.FromMinutes(70));

        Assert.Equal(new RoomPhase(RoomPhaseKind.Study, 1, TimeSpan.FromMinutes(25), TimeSpan.Zero, TimeSpan.FromMinutes(55)), study);
        Assert.Equal(RoomPhaseKind.Break, breakAt25.Kind);
        Assert.Equal(TimeSpan.FromMinutes(5), breakAt25.Remaining);
        Assert.Equal(RoomPhaseKind.Study, nextBlockAt30.Kind);
        Assert.Equal(2, nextBlockAt30.Block);
        Assert.Equal(RoomPhaseKind.None, completed.Kind);
        Assert.True(completed.IsPlanCompleted);
        Assert.Equal(TimeSpan.FromMinutes(55), completed.RoomElapsed);
    }

    [Fact]
    public void GetStudyIntervals_RunsWithAPause_ProjectsOnRoomTimeNotWallClock()
    {
        // Tramos [0,10) y [20,40) en reloj: en tiempo de sala son [0,10) y [10,30). El bloque 1 (0–25 de sala) cae en
        // [0,10) y en [20,35) del reloj; el descanso (25–30 de sala) no cuenta.
        var plan = new RoomPlan(25, 5, 2);

        var intervals = plan.GetStudyIntervals([Closed(0, 10), Closed(20, 40)], T);

        Assert.Equal([Closed(0, 10), Closed(20, 35)], intervals);
    }

    [Fact]
    public void GetStudiedTime_LeftAndReturned_CountsOnlyTheOverlapWithStudy()
    {
        // Sala: [0,10) y [20,40) en reloj -> estudio en [0,10) y [20,35).
        // Yo: dentro [0,5), salí y volví en [12,30): cuento [0,5) y [20,30) = 15 min.
        var plan = new RoomPlan(25, 5, 2);
        var runs = new[] { Closed(0, 10), Closed(20, 40) };
        var membership = new[] { Closed(0, 5), Closed(12, 30) };

        var studied = plan.GetStudiedTime(membership, runs, T);

        Assert.Equal(TimeSpan.FromMinutes(15), studied);
        Assert.Equal(T, plan.GetFirstStudiedInstant(membership, runs, T));
    }

    [Fact]
    public void Union_OverlappingAndAdjacentIntervals_MergeAndOpenOnesCloseAtNow()
    {
        var merged = RoomTimeline.Union([Closed(0, 10), Closed(5, 20), Closed(20, 25), Open(30)], T.AddMinutes(35));

        Assert.Equal([Closed(0, 25), Closed(30, 35)], merged);
    }
}
