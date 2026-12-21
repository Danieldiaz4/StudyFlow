using StudyFlow.Models;

namespace StudyFlow.Tests;

public sealed class PomodoroPlanTests
{
    private readonly PomodoroPlan _plan = new(25, 5);

    [Theory]
    [InlineData(-3 * 60, PomodoroPhase.Estudio, 1, 0, 25 * 60, 0)]
    [InlineData(28 * 60, PomodoroPhase.Descanso, 1, 1, 2 * 60, 25 * 60)]
    [InlineData(30 * 60, PomodoroPhase.Estudio, 2, 1, 25 * 60, 25 * 60)]
    [InlineData(62 * 60, PomodoroPhase.Estudio, 3, 2, 23 * 60, 52 * 60)]
    public void GetPosition_Elapsed_ReturnsPhaseBlockAndStudiedTime(int elapsedSeconds, PomodoroPhase phase, int block,
        int completed, int remainingSeconds, int studiedSeconds)
    {
        var position = _plan.GetPosition(TimeSpan.FromSeconds(elapsedSeconds));

        Assert.Equal(phase, position.Phase);
        Assert.Equal(block, position.Block);
        Assert.Equal(completed, position.CompletedBlocks);
        Assert.Equal(TimeSpan.FromSeconds(remainingSeconds), position.Remaining);
        Assert.Equal(TimeSpan.FromSeconds(studiedSeconds), position.Studied);
    }

    [Fact]
    public void GetUpcomingTransitions_DuringBreak_AlternatesFromEndOfBreak()
    {
        var transitions = _plan.GetUpcomingTransitions(TimeSpan.FromMinutes(27), 3).ToList();

        Assert.Equal(
            [
                new PomodoroTransition(TimeSpan.FromMinutes(30), PomodoroPhase.Descanso, 1),
                new PomodoroTransition(TimeSpan.FromMinutes(55), PomodoroPhase.Estudio, 2),
                new PomodoroTransition(TimeSpan.FromMinutes(60), PomodoroPhase.Descanso, 2)
            ],
            transitions);
    }
}
