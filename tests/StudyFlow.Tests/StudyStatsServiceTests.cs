using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class StudyStatsServiceTests : IAsyncDisposable
{
    // Miércoles 14/10/2026 a las 10:00 (zona local UTC en FakeTimeProvider).
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Today = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDatabase _database = new();
    private readonly StudyStatsService _service;

    public StudyStatsServiceTests() => _service = new StudyStatsService(_database.Db, new FakeTimeProvider(Now));

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task AddSessionAsync(DateTime startUtc, int minutes) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = "g", StartedAtUtc = startUtc, DurationSeconds = minutes * 60 });

    [Fact]
    public async Task GetStatsAsync_NoSessions_ReturnsZerosAndSevenDays()
    {
        var stats = await _service.GetStatsAsync();

        Assert.Equal(0, stats.TodaySeconds);
        Assert.Equal(0, stats.StreakDays);
        Assert.Equal(0, stats.WeekSessions);
        Assert.Equal(7, stats.Week.Count);
        Assert.Equal(DayOfWeek.Monday, stats.Week[0].Date.DayOfWeek);
    }

    [Fact]
    public async Task GetStatsAsync_SessionsTodayAndThisWeek_SumsTodayAndWeek()
    {
        await AddSessionAsync(Today.AddHours(8), 20);
        await AddSessionAsync(Today.AddHours(9), 15);
        await AddSessionAsync(Today.AddDays(-2).AddHours(9), 30);
        await AddSessionAsync(Today.AddDays(-3).AddHours(9), 60);

        var stats = await _service.GetStatsAsync();

        Assert.Equal(35 * 60, stats.TodaySeconds);
        Assert.Equal(65 * 60, stats.WeekSeconds);
        Assert.Equal(3, stats.WeekSessions);
        Assert.Equal(30 * 60, stats.Week[0].Seconds);
    }

    [Fact]
    public async Task GetStatsAsync_ConsecutiveDaysUntilToday_CountsStreak()
    {
        await AddSessionAsync(Today.AddHours(8), 10);
        await AddSessionAsync(Today.AddDays(-1).AddHours(8), 10);
        await AddSessionAsync(Today.AddDays(-2).AddHours(8), 10);
        await AddSessionAsync(Today.AddDays(-4).AddHours(8), 10);

        var stats = await _service.GetStatsAsync();

        Assert.Equal(3, stats.StreakDays);
    }

    [Fact]
    public async Task GetStatsAsync_StudiedYesterdayButNotToday_KeepsStreak()
    {
        await AddSessionAsync(Today.AddDays(-1).AddHours(8), 10);
        await AddSessionAsync(Today.AddDays(-2).AddHours(8), 10);

        var stats = await _service.GetStatsAsync();

        Assert.Equal(2, stats.StreakDays);
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(30, 1)]
    [InlineData(90, 2)]
    public void ToMinutes_Seconds_RoundsHalfMinuteUp(int seconds, int expected) =>
        Assert.Equal(expected, StudyStatsService.ToMinutes(seconds));

    [Fact]
    public async Task GetStatsAsync_SessionLateInLocalDay_GroupsByLocalDate()
    {
        // 23:30 en UTC+2 del martes 13 = 21:30 UTC del martes; 00:30 del miércoles 14 en UTC+2 = 22:30 UTC del martes.
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
        var service = new StudyStatsService(_database.Db, new ZonedTimeProvider(Now, zone));
        await AddSessionAsync(Today.AddDays(-1).AddHours(21).AddMinutes(30), 10);
        await AddSessionAsync(Today.AddDays(-1).AddHours(22).AddMinutes(30), 20);

        var stats = await service.GetStatsAsync();

        Assert.Equal(20 * 60, stats.TodaySeconds);
        Assert.Equal(10 * 60, stats.Week[1].Seconds);
        Assert.Equal(2, stats.StreakDays);
    }

    [Fact]
    public async Task GetStatsAsync_ZoneWithMidnightDaylightChange_DoesNotThrow()
    {
        // Zona con el cambio de hora a las 00:00 del primer domingo de septiembre (como Chile): esa medianoche no existe.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 9, 1, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 4, 1, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("MidnightDst", TimeSpan.FromHours(-4), "MidnightDst", "MidnightDst", "MidnightDst", [rule]);

        // Recorre los días en que hoy, el lunes o el inicio de la racha caen en la medianoche que no existe.
        for (var day = new DateTimeOffset(2026, 8, 25, 12, 0, 0, TimeSpan.Zero); day < new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero); day = day.AddDays(1))
            await new StudyStatsService(_database.Db, new ZonedTimeProvider(day, zone)).GetStatsAsync();
        Assert.True(zone.IsInvalidTime(new DateTime(2026, 9, 6)));
    }

    private sealed class ZonedTimeProvider(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => zone;
    }

    private async Task<StudyGoal> AddGoalAsync(string topicName, string? topicId = null)
    {
        var topic = new StudyTopic { Name = topicName };
        if (topicId is not null) topic.Id = topicId;
        var goal = new StudyGoal { TopicId = topic.Id, Title = topicName + " objetivo" };
        await _database.Db.SaveGoalAsync(goal, topic);
        return goal;
    }

    private Task AddSessionAsync(string goalId, DateTime startUtc, int minutes) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = goalId, StartedAtUtc = startUtc, DurationSeconds = minutes * 60 });

    [Fact]
    public async Task GetWeeklyGoalsAsync_GlobalAndTopicGoals_SumsThisWeekByTopicGlobalFirst()
    {
        var sql = await AddGoalAsync("SQL");
        var csharp = await AddGoalAsync("C#");
        await AddSessionAsync(sql.Id, Today.AddHours(8), 20);
        await AddSessionAsync(csharp.Id, Today.AddDays(-2).AddHours(8), 40);
        await AddSessionAsync(csharp.Id, Today.AddDays(-3).AddHours(8), 60); // Domingo de la semana anterior.
        await _service.SaveWeeklyGoalAsync(sql.TopicId, 60);
        await _service.SaveWeeklyGoalAsync(csharp.TopicId, 30);
        await _service.SaveWeeklyGoalAsync(null, 120);

        var goals = await _service.GetWeeklyGoalsAsync();

        Assert.Equal([StudyStatsService.GlobalGoalName, "C#", "SQL"], goals.Select(g => g.Name));
        Assert.Equal(60, goals[0].StudiedMinutes);
        Assert.Equal(60, goals[0].RemainingMinutes);
        Assert.True(goals[1].IsMet);
        Assert.Equal(1, goals[1].Progress);
        Assert.Equal(20, goals[2].StudiedMinutes);
        Assert.Equal("20 / 60 min", goals[2].ProgressLabel);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(StudyStatsService.MaxWeeklyGoalMinutes + 1)]
    public async Task SaveWeeklyGoalAsync_MinutesOutOfRange_ThrowsAndSavesNothing(int minutes)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _service.SaveWeeklyGoalAsync(null, minutes));

        Assert.Empty(await _database.Db.GetWeeklyGoalsAsync());
    }

    [Theory]
    [InlineData(0, 30, "Faltan 30 min")]
    [InlineData(29 * 60 + 30, 30, "Falta 1 min")]
    [InlineData(31 * 60, 30, "¡Meta cumplida!")]
    public void WeeklyGoalProgress_StudiedAndTarget_ShowsRemaining(int studiedSeconds, int target, string expected) =>
        Assert.Equal(expected, new WeeklyGoalProgress(null, "Todos", target, studiedSeconds).RemainingLabel);

    // Sesión de 15 min; después de guardarla, 1 h en la semana y racha de 3 días.
    [Theory]
    [InlineData(14, 900, true, 2700)]    // Lo primero de hoy: +1 a la racha y la meta sube 15 min.
    [InlineData(14, 1800, false, 2700)]  // Ya se había estudiado hoy: la racha no cambia.
    [InlineData(11, 0, false, 3600)]     // Empezó el domingo (semana pasada): ni la meta ni la racha cambian.
    public void GetSessionSummary_SessionDayAndOtherStudy_DerivesBeforeFromAfter(int startDay, int todaySeconds, bool streakIncreased, int weekBeforeSeconds)
    {
        var week = Enumerable.Range(0, 7).Select(d => new DayActivity(Today.AddDays(d - 2), d == 2 ? todaySeconds : 0)).ToList();
        week[0] = week[0] with { Seconds = 3600 - todaySeconds };
        var after = new StudyStats(Today, todaySeconds, 3, week, 4);
        var session = new StudySession { StartedAtUtc = new DateTime(2026, 10, startDay, 23, 50, 0, DateTimeKind.Utc), DurationSeconds = 900 };

        var summary = StudyStatsService.GetSessionSummary(session, after, new WeeklyGoalProgress(null, "Todos", 120, after.WeekSeconds), TimeZoneInfo.Utc);

        Assert.Equal(streakIncreased, summary.StreakIncreased);
        Assert.Equal(streakIncreased ? 2 : 3, summary.StreakDaysBefore);
        Assert.Equal(weekBeforeSeconds, summary.WeeklyGoalBefore!.StudiedSeconds);
        Assert.Equal(3600, summary.WeeklyGoalAfter!.StudiedSeconds);
    }

    [Fact]
    public async Task GetWeeklyGoalsAsync_ZoneWithOffsetAndSessionsAroundMonday_CountsOnlyLocalWeek()
    {
        // UTC+2: el lunes 12/10 empieza a las 22:00 UTC del domingo 11.
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
        var service = new StudyStatsService(_database.Db, new ZonedTimeProvider(Now, zone));
        var goal = await AddGoalAsync("C#");
        await AddSessionAsync(goal.Id, Today.AddDays(-3).AddHours(21).AddMinutes(30), 10); // Domingo 23:30 local.
        await AddSessionAsync(goal.Id, Today.AddDays(-3).AddHours(22).AddMinutes(30), 20); // Lunes 00:30 local.
        await service.SaveWeeklyGoalAsync(null, 60);
        await service.SaveWeeklyGoalAsync(goal.TopicId, 60);

        var goals = await service.GetWeeklyGoalsAsync();
        var stats = await service.GetStatsAsync();

        Assert.Equal(20, goals[0].StudiedMinutes);
        Assert.Equal(20, goals[1].StudiedMinutes);
        Assert.Equal(goals[0], StudyStatsService.GetGlobalWeeklyGoal(await _database.Db.GetWeeklyGoalsAsync(), stats));
        Assert.Equal(goals, await service.GetWeeklyGoalsAsync(stats));
    }

    [Fact]
    public async Task GetWeeklyGoalsAsync_ZoneWithRepeatedMondayMidnight_CountsFirstPass()
    {
        // UTC+1 con horario de verano: el primer lunes de octubre a la 01:00 (verano) se vuelve a las 00:00,
        // así que el lunes 05/10/2026 de 00:00 a 00:59 se repite. La primera vuelta empieza a las 22:00 UTC del domingo.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 1, DayOfWeek.Monday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("RepeatedMidnight", TimeSpan.FromHours(1), "RepeatedMidnight", "RepeatedMidnight", "RepeatedMidnight", [rule]);
        Assert.True(zone.IsAmbiguousTime(new DateTime(2026, 10, 5, 0, 30, 0)));
        var service = new StudyStatsService(_database.Db, new ZonedTimeProvider(new DateTimeOffset(2026, 10, 7, 12, 0, 0, TimeSpan.Zero), zone));
        var goal = await AddGoalAsync("C#");
        await AddSessionAsync(goal.Id, new DateTime(2026, 10, 4, 21, 30, 0, DateTimeKind.Utc), 5);  // Domingo 23:30 local.
        await AddSessionAsync(goal.Id, new DateTime(2026, 10, 4, 22, 30, 0, DateTimeKind.Utc), 20); // Lunes 00:30, primera vuelta.
        await AddSessionAsync(goal.Id, new DateTime(2026, 10, 4, 23, 30, 0, DateTimeKind.Utc), 10); // Lunes 00:30, segunda vuelta.
        await service.SaveWeeklyGoalAsync(null, 60);
        await service.SaveWeeklyGoalAsync(goal.TopicId, 60);

        var stats = await service.GetStatsAsync();
        var fromStats = await service.GetWeeklyGoalsAsync(stats);
        var current = await service.GetWeeklyGoalsAsync();

        Assert.Equal(30 * 60, stats.Week[0].Seconds);
        Assert.Equal(30, current[0].StudiedMinutes);
        Assert.Equal(30, current[1].StudiedMinutes);
        Assert.Equal(StudyStatsService.GetGlobalWeeklyGoal(await _database.Db.GetWeeklyGoalsAsync(), stats), fromStats[0]);
        Assert.Equal(fromStats[0], current[0]);
    }

    [Fact]
    public async Task GetWeeklyGoalsAsync_ZoneWhereMondayMidnightDoesNotExist_MatchesStats()
    {
        // UTC-4 que adelanta la hora a las 00:00 del primer lunes de septiembre: el lunes 07/09/2026 empieza a la 01:00 (UTC-3).
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 9, 1, DayOfWeek.Monday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 4, 1, DayOfWeek.Sunday));
        var zone = TimeZoneInfo.CreateCustomTimeZone("MidnightDst", TimeSpan.FromHours(-4), "MidnightDst", "MidnightDst", "MidnightDst", [rule]);
        Assert.True(zone.IsInvalidTime(new DateTime(2026, 9, 7)));
        var service = new StudyStatsService(_database.Db, new ZonedTimeProvider(new DateTimeOffset(2026, 9, 9, 12, 0, 0, TimeSpan.Zero), zone));
        var goal = await AddGoalAsync("C#");
        await AddSessionAsync(goal.Id, new DateTime(2026, 9, 7, 3, 30, 0, DateTimeKind.Utc), 5);  // Domingo 23:30 local.
        await AddSessionAsync(goal.Id, new DateTime(2026, 9, 7, 4, 30, 0, DateTimeKind.Utc), 20); // Lunes 01:30 local.
        await service.SaveWeeklyGoalAsync(null, 60);
        await service.SaveWeeklyGoalAsync(goal.TopicId, 60);

        var stats = await service.GetStatsAsync();
        var current = await service.GetWeeklyGoalsAsync();

        Assert.Equal(20 * 60, stats.WeekSeconds);
        Assert.Equal(20, current[0].StudiedMinutes);
        Assert.Equal(20, current[1].StudiedMinutes);
        Assert.Equal(current, await service.GetWeeklyGoalsAsync(stats));
    }

    // --- Tendencias: semana elegida, comparación, reparto e historial de metas ---

    private static readonly DateTime ThisMonday = new(2026, 10, 12);

    [Fact]
    public async Task GetWeekActivityAsync_PastWeek_ReturnsItsDaysSessionsAndPreviousWeekTotal()
    {
        var lastMonday = ThisMonday.AddDays(-7);
        await AddSessionAsync("g", lastMonday.AddDays(-1).AddHours(9), 50); // Semana anterior a la elegida.
        await AddSessionAsync("g", lastMonday.AddHours(9), 30);
        await AddSessionAsync("g", lastMonday.AddDays(6).AddHours(20), 15);
        await AddSessionAsync("g", ThisMonday.AddHours(9), 99); // Fuera: semana siguiente.

        var week = await _service.GetWeekActivityAsync(lastMonday.AddDays(3)); // Cualquier día de la semana vale.

        Assert.Equal(lastMonday, week.Monday);
        Assert.Equal(7, week.Days.Count);
        Assert.Equal(45 * 60, week.Seconds);
        Assert.Equal(2, week.Sessions);
        Assert.Equal(50 * 60, week.PreviousWeekSeconds);
        Assert.Equal(0, week.PreviousSecondsThrough(5)); // La sesión anterior fue en domingo.
        Assert.Equal(50 * 60, week.PreviousSecondsThrough(6));
        Assert.Equal(30 * 60, week.Days[0].Seconds);
        Assert.Equal(15 * 60, week.Days[6].Seconds);
    }

    [Fact]
    public async Task GetTopicSharesAsync_TopicsAndDeletedGoal_OrdersByTimeAndGroupsDeleted()
    {
        var sql = await AddGoalAsync("SQL");
        var csharp = await AddGoalAsync("C#");
        await AddSessionAsync(sql.Id, ThisMonday.AddHours(9), 30);
        await AddSessionAsync(csharp.Id, ThisMonday.AddHours(10), 60);
        await AddSessionAsync("borrado", ThisMonday.AddHours(11), 10);
        await AddSessionAsync(sql.Id, ThisMonday.AddDays(-1), 500); // Otra semana.
        var week = await _service.GetWeekActivityAsync(ThisMonday);

        var shares = await _service.GetTopicSharesAsync(week);

        Assert.Equal(["C#", "SQL", StudyStatsService.DeletedGoalsName], shares.Select(s => s.Name));
        Assert.Equal([60, 30, 10], shares.Select(s => s.Minutes));
        Assert.Null(shares[2].TopicId);
        Assert.Equal(1, shares.Sum(s => s.Share), 6);
        Assert.Equal("1 h · 60 %", shares[0].ValueLabel);
        Assert.Equal("C#: 1 hora, 60 % de la semana", shares[0].Description);
    }

    [Fact]
    public async Task GetWeeklyGoalsAsync_PastWeek_UsesGoalsInEffectThenAndPastTense()
    {
        var lastMonday = ThisMonday.AddDays(-7);
        var goal = await AddGoalAsync("C#");
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 60 }, lastMonday);
        await _service.SaveWeeklyGoalAsync(null, 300); // Esta semana: no cambia la pasada.
        await _service.SaveWeeklyGoalAsync(goal.TopicId, 30); // Meta de tema nueva: no existía la semana pasada.
        await AddSessionAsync(goal.Id, lastMonday.AddHours(9), 40);
        var week = await _service.GetWeekActivityAsync(lastMonday);

        var goals = await _service.GetWeeklyGoalsAsync(week, ThisMonday);

        var global = Assert.Single(goals);
        Assert.Equal(60, global.TargetMinutes);
        Assert.True(global.IsPastWeek);
        Assert.Equal("Faltaron 20 min", global.RemainingLabel);
        Assert.Equal("Todos los temas: 40 minutos de 1 hora esa semana. Faltaron 20 minutos.", global.Description);
        var current = await _service.GetWeeklyGoalsAsync(await _service.GetWeekActivityAsync(ThisMonday), ThisMonday);
        Assert.Equal([300, 30], current.Select(g => g.TargetMinutes));
        Assert.All(current, g => Assert.False(g.IsPastWeek));
    }

    [Fact]
    public async Task GetFirstWeekStartAsync_ZoneWithOffset_ReturnsLocalMondayOfFirstSession()
    {
        // Domingo 11/10 a las 23:00 UTC es ya lunes 12/10 en UTC+2.
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
        var service = new StudyStatsService(_database.Db, new ZonedTimeProvider(Now, zone));
        await AddSessionAsync("g", new DateTime(2026, 10, 11, 23, 0, 0, DateTimeKind.Utc), 10);
        await AddSessionAsync("g", new DateTime(2026, 10, 14, 8, 0, 0, DateTimeKind.Utc), 10);

        Assert.Equal(ThisMonday, await service.GetFirstWeekStartAsync());
        Assert.Equal(ThisMonday, service.GetCurrentWeekStart());
    }

    // Regresión: en el móvil «2 h 45 min de 5 h» dejaba la «h» sola en otra línea. La duración no se parte.
    [Theory]
    [InlineData(165)]
    [InlineData(300)]
    [InlineData(45)]
    public void FormatDurationUnbroken_AnyDuration_HasNoBreakableSpaces(int minutes)
    {
        var text = StudyStatsService.FormatDurationUnbroken(minutes);

        Assert.DoesNotContain(' ', text);
        Assert.Equal(StudyStatsService.FormatDuration(minutes), text.Replace(StudyStatsService.NoBreakSpace, ' '));
    }
}
