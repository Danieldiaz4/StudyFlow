using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DBManagerTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task SaveGoalAsync_WithNewTopic_SavesTopicAndGoal()
    {
        var topic = new StudyTopic { Name = "C#" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "async/await" };

        await _database.Db.SaveGoalAsync(goal, topic);

        Assert.Equal("C#", Assert.Single(await _database.Db.GetTopicsAsync()).Name);
        Assert.Equal(goal.Id, Assert.Single(await _database.Db.GetGoalsAsync()).Id);
    }

    [Fact]
    public async Task HasTopicsOrGoalsAsync_ArchivedGoalOrEmptyTopic_BothCountAsExistingData()
    {
        var db = _database.Db;
        var topic = new StudyTopic { Name = "Álgebra" };
        var goal = new StudyGoal { Title = "Matrices", TopicId = topic.Id, Status = GoalStatus.Archivado };
        Assert.False(await db.HasTopicsOrGoalsAsync());
        await db.SaveGoalAsync(goal);
        Assert.True(await db.HasTopicsOrGoalsAsync());
        await db.SaveGoalAsync(goal, topic);
        await db.DeleteGoalAsync(goal);
        Assert.True(await db.HasTopicsOrGoalsAsync());
    }

    [Fact]
    public async Task FirstUse_ConcurrentWrites_CreatesTablesOnceAndKeepsAllData()
    {
        // BD nueva: la creación perezosa de tablas se dispara a la vez desde varias operaciones.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            _database.Db.SaveGoalAsync(new StudyGoal { Title = $"g{i}" }, new StudyTopic { Name = $"t{i}" })));

        Assert.Equal(8, (await _database.Db.GetGoalsAsync()).Count());
        Assert.Equal(8, (await _database.Db.GetTopicsAsync()).Count());
        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
    }

    [Fact]
    public async Task CountPendingGoalsAsync_MixedStatuses_CountsOnlyPendingAndInProgress()
    {
        foreach (var status in new[] { GoalStatus.PorEmpezar, GoalStatus.EnProgreso, GoalStatus.Completado, GoalStatus.Archivado, GoalStatus.PorEmpezar })
            await _database.Db.SaveGoalAsync(new StudyGoal { Title = status.ToString(), Status = status });

        Assert.Equal(3, await _database.Db.CountPendingGoalsAsync());
    }

    [Fact]
    public async Task GetSessionsBetweenAsync_SessionsAroundRange_ReturnsOnlyThoseInside()
    {
        var from = new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(7);
        foreach (var start in new[] { from.AddSeconds(-1), from, to.AddSeconds(-1), to })
            await _database.Db.SaveSessionAsync(new StudySession { GoalId = "g", StartedAtUtc = start, DurationSeconds = 60 });

        var sessions = await _database.Db.GetSessionsBetweenAsync(from, to);

        Assert.Equal([from, to.AddSeconds(-1)], sessions.Select(s => s.StartedAtUtc).Order());
    }

    [Fact]
    public async Task MigrationFromV11_OpenSessionAndBackup_StayWithoutLimit()
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = goal.Id, AccumulatedTicks = 42 });
        _database.ExecuteRaw("ALTER TABLE ActiveStudySession DROP COLUMN FreeMinutes");
        _database.ExecuteRaw("PRAGMA user_version = 11");
        var backup = _database.FilePath + ".v11";
        File.Copy(_database.FilePath, backup);

        var reopened = new DBManager(_database.FilePath);
        var active = await reopened.GetActiveSessionAsync();
        Assert.Equal((42L, 0), (active!.AccumulatedTicks, active.FreeMinutes));
        Assert.Equal(DBManager.SchemaVersion, await reopened.GetSchemaVersionAsync());

        await reopened.RestoreFromAsync(backup);
        Assert.Null(await reopened.GetActiveSessionAsync());
        Assert.NotNull(await reopened.GetGoalAsync(goal.Id));
        await reopened.SaveActiveSessionAsync(new ActiveStudySession { GoalId = goal.Id, FreeMinutes = 50 });
        Assert.Equal(50, (await reopened.GetActiveSessionAsync())!.FreeMinutes);
    }

    [Fact]
    public async Task InitializeAsync_NewDatabase_SetsCurrentSchemaVersion()
    {
        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
    }

    [Fact]
    public async Task InitializeAsync_DatabaseWithoutVersion_MigratesAndKeepsData()
    {
        // BD creada antes del versionado: tablas v1 con datos y user_version = 0.
        // DBManager inicializa de forma perezosa, así que aún no ha tocado el archivo.
        var legacy = new SQLiteAsyncConnection(_database.FilePath);
        await legacy.CreateTablesAsync<StudyTopic, StudyGoal, StudySession>();
        await legacy.InsertAsync(new StudyGoal { Title = "async/await" });
        await legacy.CloseAsync();

        var goals = await _database.Db.GetGoalsAsync();
        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = goals[0].Id });

        Assert.Equal("async/await", Assert.Single(goals).Title);
        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        Assert.NotNull(await _database.Db.GetActiveSessionAsync());
    }

    [Fact]
    public async Task FinishActiveSessionAsync_ActiveSession_SavesSessionAndDeletesActive()
    {
        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = "g", AccumulatedTicks = TimeSpan.FromMinutes(1).Ticks });

        await _database.Db.FinishActiveSessionAsync(new StudySession { GoalId = "g", DurationSeconds = 60 });

        Assert.Null(await _database.Db.GetActiveSessionAsync());
        Assert.Equal(60, Assert.Single(await _database.Db.GetSessionsForGoalAsync("g")).DurationSeconds);
    }

    [Fact]
    public async Task InitializeAsync_VersionTwoDatabase_MarksStartedGoalsInProgressAndKeepsOthers()
    {
        // BD en la versión 2: objetivos «por empezar» con sesiones de antes de que se asignara «en progreso».
        var withSession = new StudyGoal { Title = "con sesión" };
        var withActiveSession = new StudyGoal { Title = "con sesión en curso" };
        var withoutSessions = new StudyGoal { Title = "sin sesiones" };
        var completed = new StudyGoal { Title = "completado", Status = GoalStatus.Completado };
        var legacy = new SQLiteAsyncConnection(_database.FilePath);
        await legacy.CreateTablesAsync<StudyTopic, StudyGoal, StudySession, ActiveStudySession>();
        await legacy.InsertAllAsync(new[] { withSession, withActiveSession, withoutSessions, completed });
        await legacy.InsertAsync(new StudySession { GoalId = withSession.Id, DurationSeconds = 60 });
        await legacy.InsertAsync(new StudySession { GoalId = completed.Id, DurationSeconds = 60 });
        await legacy.InsertAsync(new ActiveStudySession { GoalId = withActiveSession.Id });
        await legacy.ExecuteAsync("PRAGMA user_version = 2");
        await legacy.CloseAsync();

        var statuses = (await _database.Db.GetGoalsAsync()).ToDictionary(g => g.Title, g => g.Status);

        Assert.Equal(GoalStatus.EnProgreso, statuses["con sesión"]);
        Assert.Equal(GoalStatus.EnProgreso, statuses["con sesión en curso"]);
        Assert.Equal(GoalStatus.PorEmpezar, statuses["sin sesiones"]);
        Assert.Equal(GoalStatus.Completado, statuses["completado"]);
        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
    }

    [Theory]
    [InlineData(GoalStatus.PorEmpezar, GoalStatus.EnProgreso)]
    [InlineData(GoalStatus.Completado, GoalStatus.Completado)]
    [InlineData(GoalStatus.Archivado, GoalStatus.Archivado)]
    public async Task SaveActiveSessionAsync_GoalWithStatus_OnlyMovesNotStartedToInProgress(GoalStatus initial, GoalStatus expected)
    {
        var goal = new StudyGoal { Status = initial };
        await _database.Db.SaveGoalAsync(goal);

        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = goal.Id });

        Assert.Equal(expected, (await _database.Db.GetGoalAsync(goal.Id))?.Status);
    }

    [Fact]
    public async Task InitializeAsync_VersionFourDatabase_AddsPomodoroColumnsAndKeepsActiveSession()
    {
        // Tabla de la sesión en curso tal como era en la v4, sin las columnas del modo Pomodoro.
        var legacy = new SQLiteAsyncConnection(_database.FilePath);
        await legacy.CreateTablesAsync<StudyTopic, StudyGoal, StudySession, WeeklyGoal>();
        await legacy.ExecuteAsync(
            "CREATE TABLE ActiveStudySession (Id integer primary key not null, GoalId varchar, StartedAtUtc bigint, " +
            "AccumulatedTicks bigint, RunningSinceUtc bigint, Notes varchar)");
        await legacy.ExecuteAsync(
            "INSERT INTO ActiveStudySession (Id, GoalId, StartedAtUtc, AccumulatedTicks, Notes) VALUES (1, 'g1', 0, ?, 'nota')",
            TimeSpan.FromMinutes(3).Ticks);
        await legacy.ExecuteAsync("PRAGMA user_version = 4");
        await legacy.CloseAsync();

        var active = await _database.Db.GetActiveSessionAsync();

        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        Assert.NotNull(active);
        Assert.Equal("nota", active.Notes);
        Assert.Equal(TimeSpan.FromMinutes(3).Ticks, active.AccumulatedTicks);
        Assert.Equal(SessionMode.Libre, active.Mode);
    }

    [Fact]
    public async Task InitializeAsync_VersionFiveDatabaseWithGoals_SeedsHistoryFromCurrentWeek()
    {
        var legacy = new SQLiteAsyncConnection(_database.FilePath);
        await legacy.CreateTablesAsync<StudyTopic, StudyGoal, StudySession, WeeklyGoal, ActiveStudySession>();
        await legacy.InsertAsync(new WeeklyGoal { Minutes = 120 });
        await legacy.ExecuteAsync("PRAGMA user_version = 5");
        await legacy.CloseAsync();

        var thisWeek = await _database.Db.GetWeeklyGoalsForWeekAsync(ThisWeek);
        var lastWeek = await _database.Db.GetWeeklyGoalsForWeekAsync(ThisWeek.AddDays(-7));

        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        Assert.Equal(120, Assert.Single(thisWeek).Minutes);
        Assert.Empty(lastWeek);
    }

    [Fact]
    public async Task GetWeeklyGoalsForWeekAsync_GoalChangedAndRemoved_ReturnsGoalInEffectEachWeek()
    {
        var first = new DateTime(2026, 9, 28);
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 60 }, first);
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Id = "topic", Minutes = 30 }, first);
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 90 }, first.AddDays(14));
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 100 }, first.AddDays(14)); // Mismo día: sustituye.
        await _database.Db.DeleteWeeklyGoalAsync("topic", first.AddDays(14));

        Assert.Empty(await _database.Db.GetWeeklyGoalsForWeekAsync(first.AddDays(-7)));
        var week1 = await _database.Db.GetWeeklyGoalsForWeekAsync(first.AddDays(7));
        Assert.Equal(new[] { ("global", 60), ("topic", 30) }, week1.OrderBy(g => g.Id).Select(g => (g.Id, g.Minutes)));
        var week3 = await _database.Db.GetWeeklyGoalsForWeekAsync(first.AddDays(21));
        Assert.Equal(100, Assert.Single(week3).Minutes);
    }

    [Theory]
    [InlineData("2026-10-12", "2026-10-12")] // Lunes.
    [InlineData("2026-10-14", "2026-10-12")] // Miércoles.
    [InlineData("2026-10-18", "2026-10-12")] // Domingo.
    public void WeekStartOf_AnyDay_ReturnsMonday(string day, string monday) =>
        Assert.Equal(DateTime.Parse(monday), DBManager.WeekStartOf(DateTime.Parse(day).AddHours(15)));

    public static TheoryData<int> RangeQueries => [0, 1, 2, 3, 4];

    [Theory]
    [MemberData(nameof(RangeQueries))]
    public async Task RangeQueries_LocalKind_ThrowArgumentException(int query)
    {
        var utc = new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
        var local = new DateTime(2026, 10, 19, 0, 0, 0, DateTimeKind.Local);
        Func<DateTime, DateTime, Task> call = query switch
        {
            0 => (f, t) => _database.Db.GetStudiedSecondsByGoalAsync(f, t),
            1 => (f, t) => _database.Db.GetStudiedSecondsByTopicAsync(f, t),
            2 => (f, t) => _database.Db.GetSessionTimesBetweenAsync(f, t),
            3 => (f, t) => _database.Db.GetStudiedSecondsTotalAsync(f, t),
            _ => (f, t) => _database.Db.GetSessionsBetweenAsync(f, t),
        };

        await Assert.ThrowsAsync<ArgumentException>(() => call(local, local.AddDays(7)));
        await Assert.ThrowsAsync<ArgumentException>(() => call(utc, local));
    }

    private static readonly DateTime ReminderCreated = new(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);

    private static StudyReminder Reminder(int minuteOfDay, int createdOffsetMinutes = 0, ReminderDays days = ReminderDays.All) =>
        new() { MinuteOfDay = minuteOfDay, Days = days, CreatedAtUtc = ReminderCreated.AddMinutes(createdOffsetMinutes) };

    [Fact]
    public async Task InitializeAsync_VersionSixDatabase_AddsRemindersTableAndKeepsData()
    {
        var legacy = new SQLiteAsyncConnection(_database.FilePath);
        await legacy.CreateTablesAsync<StudyTopic, StudyGoal, StudySession, WeeklyGoal, ActiveStudySession>();
        await legacy.CreateTableAsync<WeeklyGoalHistory>();
        var topic = new StudyTopic { Name = "SQL" };
        await legacy.InsertAsync(topic);
        await legacy.InsertAsync(new StudyGoal { TopicId = topic.Id, Title = "joins" });
        await legacy.InsertAsync(new WeeklyGoal { Minutes = 90 });
        await legacy.ExecuteAsync("PRAGMA user_version = 6");
        await legacy.CloseAsync();

        Assert.Empty(await _database.Db.GetRemindersAsync());
        await _database.Db.SaveReminderAsync(Reminder(8 * 60));

        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        Assert.Single(await _database.Db.GetRemindersAsync());
        Assert.Equal("SQL", Assert.Single(await _database.Db.GetTopicsAsync()).Name);
        Assert.Equal("joins", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
        Assert.Equal(90, Assert.Single(await _database.Db.GetWeeklyGoalsAsync()).Minutes);
    }

    [Theory]
    [InlineData(8, 30, 45, 8 * 60 + 30)] // Los segundos se descartan.
    [InlineData(23, 59, 59, 1439)]
    [InlineData(24, 10, 0, 10)] // Un día completo vuelve a la medianoche.
    public void Time_Set_StoresWholeMinutesOfDay(int hours, int minutes, int seconds, int expected) =>
        Assert.Equal(expected, new StudyReminder { Time = new TimeSpan(hours, minutes, seconds) }.MinuteOfDay);

    [Fact]
    public void IncludesDay_WeekdaysReminder_IncludesMondayToFridayOnly()
    {
        var reminder = new StudyReminder { Days = ReminderDays.Weekdays };

        Assert.True(reminder.IncludesDay(DayOfWeek.Monday));
        Assert.True(reminder.IncludesDay(DayOfWeek.Friday));
        Assert.False(reminder.IncludesDay(DayOfWeek.Saturday));
        Assert.False(reminder.IncludesDay(DayOfWeek.Sunday));
        Assert.False(new StudyReminder { Days = ReminderDays.None }.IncludesDay(DayOfWeek.Monday));
    }
}
