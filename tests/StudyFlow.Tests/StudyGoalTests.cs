using StudyFlow.Models;

namespace StudyFlow.Tests;

public sealed class StudyGoalTests
{
    [Fact]
    public void Progress_StudiedMoreThanEstimate_IsCappedAtOne()
    {
        var goal = new StudyGoal { EstimatedMinutes = 30, StudiedSeconds = 45 * 60 };

        Assert.Equal(1, goal.Progress);
        Assert.Equal("45 / 30 min", goal.ProgressLabel);
    }

    [Theory]
    [InlineData(20, "0 min")]
    [InlineData(59 * 60 + 30, "1 h 00 min")]
    [InlineData(65 * 60, "1 h 05 min")]
    [InlineData(89 * 3600 + 27 * 60, "89 h 27 min")]
    public void DurationLabel_Seconds_ShowsReadableHoursAndMinutes(int seconds, string expected) =>
        Assert.Equal(expected, new StudySession { DurationSeconds = seconds }.DurationLabel);
}
