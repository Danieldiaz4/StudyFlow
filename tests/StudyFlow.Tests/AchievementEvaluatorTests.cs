using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests;

public sealed class AchievementEvaluatorTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
    private readonly AchievementEvaluator _evaluator = new();

    private static AchievementSession Session(DateTime day, int seconds = 1, string? topicId = null) =>
        new() { StartedAtUtc = DateTime.SpecifyKind(day, DateTimeKind.Utc), DurationSeconds = seconds, TopicId = topicId };

    private IReadOnlyList<AchievementProgress> Evaluate(IEnumerable<AchievementSession> sessions,
        IEnumerable<WeeklyGoalHistory>? goals = null, IEnumerable<string>? topics = null,
        DateTime? now = null, TimeZoneInfo? zone = null) =>
        _evaluator.Evaluate(new AchievementSnapshot(1, 0, AchievementCatalog.Version, sessions.ToArray(),
                (goals ?? []).ToArray(), (topics ?? []).ToArray(), []), now ?? Now, zone ?? TimeZoneInfo.Utc);

    private static AchievementProgress Item(IReadOnlyList<AchievementProgress> all, string id) =>
        Assert.Single(all, item => item.Definition.Id == id);

    [Fact]
    public void Evaluate_EmptyHistory_ReturnsFullCatalogWithZeroProgress()
    {
        var result = Evaluate([]);

        Assert.Equal(AchievementCatalog.All.Count, result.Count);
        Assert.All(result, item => Assert.Equal(0, item.Current));
        Assert.All(result, item => Assert.Equal(0, item.Progress));
        Assert.All(result, item => Assert.False(item.IsUnlocked));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    public void Evaluate_SessionThreshold_UsesOnlyPositiveCompletedSeconds(int seconds, int expected)
    {
        var result = Evaluate([Session(Now.AddDays(-1), seconds)]);

        Assert.Equal(expected, Item(result, "first-session").Current);
    }

    [Theory]
    [InlineData(6, 6)]
    [InlineData(7, 7)]
    [InlineData(8, 8)]
    public void Evaluate_DistinctDaysThreshold_IgnoresDuplicateSessionsOnSameDate(int dayCount, int expected)
    {
        var sessions = Enumerable.Range(0, dayCount).Select(i => Session(Now.Date.AddDays(-dayCount + i), 1)).ToList();
        sessions.Add(Session(Now.Date.AddDays(-dayCount), 10));
        sessions.Add(Session(Now.Date.AddDays(-dayCount), 20));

        var result = Evaluate(sessions);

        Assert.Equal(expected, Item(result, "days-7").Current);
    }

    [Fact]
    public void Evaluate_WeekDays_UsesMaximumDistinctDaysWithinAnyMondayToSundayWeek()
    {
        var sessions = new[]
        {
            Session(new DateTime(2026, 11, 2, 8, 0, 0), 1),
            Session(new DateTime(2026, 11, 3, 8, 0, 0), 1),
            Session(new DateTime(2026, 11, 4, 8, 0, 0), 1),
            Session(new DateTime(2026, 11, 8, 8, 0, 0), 1),
            Session(new DateTime(2026, 11, 9, 8, 0, 0), 1)
        };

        Assert.Equal(4, Item(Evaluate(sessions), "week-days-4").Current);
    }

    [Fact]
    public void Evaluate_Streak_UsesLongestConsecutiveRunAndResetsAfterGap()
    {
        var sessions = new[]
        {
            Session(Now.Date.AddDays(-9)), Session(Now.Date.AddDays(-8)), Session(Now.Date.AddDays(-7)),
            Session(Now.Date.AddDays(-4)), Session(Now.Date.AddDays(-2)), Session(Now.Date.AddDays(-1))
        };

        Assert.Equal(3, Item(Evaluate(sessions), "streak-3").Current);
    }

    [Theory]
    [InlineData(7, 0)]
    [InlineData(8, 1)]
    [InlineData(9, 1)]
    public void Evaluate_Return7_RequiresSevenCompleteEmptyDates(int dateGap, int expected)
    {
        var sessions = new[] { Session(Now.Date.AddDays(-dateGap)), Session(Now.Date) };

        Assert.Equal(expected, Item(Evaluate(sessions), "return-7").Current);
    }

    [Fact]
    public void Evaluate_WeeklyGoal_UsesLatestKnownGoalPerWeekAndExistingTopics()
    {
        var monday = new DateTime(2026, 11, 9);
        var sessions = new[]
        {
            Session(monday.AddHours(2), 1200, "topic-a"), Session(monday.AddHours(3), 600, "topic-b")
        };
        var goals = new[]
        {
            WeeklyGoalHistory.For(monday, WeeklyGoal.GlobalId, 60),
            WeeklyGoalHistory.For(monday, "topic-a", 20),
            WeeklyGoalHistory.For(monday, "topic-b", 11),
            WeeklyGoalHistory.For(monday, "deleted-topic", 1)
        };

        Assert.Equal(1, Item(Evaluate(sessions, goals, ["topic-a", "topic-b"]), "weekly-goal").Current);
    }

    [Fact]
    public void Evaluate_WeeklyGoalDoesNotApplyCurrentGoalToEarlierWeekOrAfterRemoval()
    {
        var oldWeek = new DateTime(2026, 10, 26);
        var currentWeek = new DateTime(2026, 11, 9);
        var sessions = new[] { Session(oldWeek.AddHours(1), 60), Session(currentWeek.AddHours(1), 600) };
        var history = new[]
        {
            WeeklyGoalHistory.For(currentWeek, WeeklyGoal.GlobalId, 1),
            WeeklyGoalHistory.For(currentWeek, "topic-a", 0)
        };

        Assert.Equal(1, Item(Evaluate(sessions, history, ["topic-a"]), "weekly-goal").Current);
        Assert.Equal(0, Item(Evaluate([Session(oldWeek.AddHours(1), 60)], history), "weekly-goal").Current);
    }

    [Fact]
    public void Evaluate_GoalWeeks_CountsEachWeekOnceWithTheGoalInForce()
    {
        // Lunes de seis semanas seguidas.
        var weeks = Enumerable.Range(0, 6).Select(i => new DateTime(2026, 10, 5).AddDays(7 * i)).ToArray();
        var sessions = new[]
        {
            Session(weeks[0].AddHours(1), 36000, "topic"), // Antes de tener metas: no cuenta aunque se estudiara mucho.
            Session(weeks[1].AddHours(1), 1200, "topic"),  // Cumple la global (20) y la del tema (10): una sola semana.
            Session(weeks[2].AddHours(1), 1200, "topic"),  // La global sube a 60 y la del tema se quita: no llega.
            Session(weeks[3].AddHours(1), 1800, "topic"), Session(weeks[3].AddDays(2), 1800, "topic"), // 60 entre dos días.
            Session(weeks[5].AddHours(1), 3599, "topic")   // Le falta un segundo.
        };
        var goals = new[]
        {
            WeeklyGoalHistory.For(weeks[1], WeeklyGoal.GlobalId, 20), WeeklyGoalHistory.For(weeks[1], "topic", 10),
            WeeklyGoalHistory.For(weeks[2], WeeklyGoal.GlobalId, 60), WeeklyGoalHistory.For(weeks[2], "topic", 0)
        };

        var result = Evaluate(sessions, goals, ["topic"]);

        Assert.Equal(2, Item(result, "weekly-goals-4").Current);
        Assert.Equal(2, Item(result, "weekly-goals-12").Current);
        Assert.Equal(1, Item(result, "weekly-goal").Current);
    }

    [Theory]
    [InlineData("sessions-100", 100)]
    [InlineData("days-100", 100)]
    [InlineData("streak-7", 7)]
    [InlineData("streak-30", 30)]
    public void Evaluate_NewThresholds_AreReachedOnTheExactCount(string id, int target)
    {
        AchievementSession[] Days(int count) => [.. Enumerable.Range(1, count).Select(i => Session(Now.Date.AddDays(-i)))];

        Assert.True(Item(Evaluate(Days(target - 1)), id).Progress < 1);
        Assert.Equal(1, Item(Evaluate(Days(target)), id).Progress);
    }

    [Fact]
    public void Evaluate_SessionCrossingMidnight_CountsOnlyTheStartDateAndAllItsSeconds()
    {
        // Empieza a las 23:50 UTC del día 10 y dura una hora: cuenta como día 10, sin partirse a medianoche.
        var result = Evaluate([Session(new DateTime(2026, 11, 10, 23, 50, 0), 3600)]);

        Assert.Equal(1, Item(result, "days-7").Current);
        Assert.Equal(3600, Item(result, "hours-10").Current);
    }

    [Theory]
    [InlineData("hours-10", 35999, false)]
    [InlineData("hours-10", 36000, true)]
    [InlineData("hours-500", 1799999, false)]
    [InlineData("hours-500", 1800000, true)]
    public void Evaluate_SecondsBoundaries_ReachTargetOnlyAtExactSeconds(string id, int seconds, bool reached)
    {
        var item = Item(Evaluate([Session(Now.Date.AddDays(-1), seconds)]), id);

        Assert.Equal(seconds, item.Current);
        Assert.Equal(reached, item.Progress == 1);
    }

    [Fact]
    public void Evaluate_ConsecutiveDaysAcrossDaylightSavingChange_StillFormStreak()
    {
        // Europa Central (Windows). El 29/03/2026 es un día local de 23 h (CET → CEST).
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var sessions = new[]
        {
            Session(new DateTime(2026, 3, 28, 12, 0, 0), 60),
            Session(new DateTime(2026, 3, 29, 12, 0, 0), 60),
            Session(new DateTime(2026, 3, 30, 12, 0, 0), 60)
        };

        var result = Evaluate(sessions, now: new DateTime(2026, 3, 31, 12, 0, 0, DateTimeKind.Utc), zone: madrid);

        Assert.Equal(3, Item(result, "streak-3").Current);
        Assert.Equal(3, Item(result, "days-7").Current);
    }
}
