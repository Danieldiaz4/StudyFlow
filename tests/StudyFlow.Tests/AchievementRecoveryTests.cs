using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Recuperación del estado de logros: reinicio con revisión pendiente, fila de estado borrada y sesiones de 0 s
/// (que no deben dejar el catálogo sin incorporar: la primera sesión real se celebra como nueva, no como histórica).
/// </summary>
public sealed class AchievementRecoveryTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Start);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private AchievementService NewService(DBManager db) => new(db, _time, new AchievementEvaluator());

    private Task AddSessionAsync(DBManager db, DateTimeOffset startedAt, int seconds = 60) =>
        db.SaveSessionAsync(new StudySession { GoalId = "goal", StartedAtUtc = startedAt.UtcDateTime, DurationSeconds = seconds });

    [Fact]
    public async Task ClaimCelebrationsAsync_PendingRevisionAfterRestart_ConcedesWithNewInstances()
    {
        await NewService(_database.Db).EvaluateAsync();
        await AddSessionAsync(_database.Db, Start.AddMinutes(-5));
        // Sin evaluar: la revisión de datos queda por delante de la procesada (la app se cerró antes de evaluar).
        var pending = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.NotEqual(pending.DataRevision, pending.ProcessedRevision);

        // Reinicio: DBManager y AchievementService nuevos sobre el mismo archivo.
        var restarted = new DBManager(_database.FilePath);
        try
        {
            var batch = await NewService(restarted).ClaimCelebrationsAsync();

            Assert.Equal(["first-session"], batch.AchievementIds);
            var state = await restarted.GetAchievementEvaluationStateAsync();
            Assert.Equal(state.DataRevision, state.ProcessedRevision);
        }
        finally { await restarted.CloseAsync(); }
    }

    [Fact]
    public async Task SaveSessionAsync_EvaluationStateRowDeleted_RecreatesItAndKeepsRevisionsConsistent()
    {
        await NewService(_database.Db).EvaluateAsync();
        _database.ExecuteRaw("DELETE FROM AchievementEvaluationState");

        await AddSessionAsync(_database.Db, Start.AddMinutes(-5));

        var state = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.True(state.DataRevision > 0);
        Assert.Equal(["first-session"], (await NewService(_database.Db).ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task EvaluateAsync_OnlyZeroSecondSessions_KeepsCurrentCatalogAndCelebratesFirstRealSession()
    {
        await AddSessionAsync(_database.Db, Start.AddDays(-1), 0);
        var service = NewService(_database.Db);
        await service.EvaluateAsync();
        Assert.Equal(AchievementCatalog.Version, (await _database.Db.GetAchievementEvaluationStateAsync()).CatalogVersion);

        await AddSessionAsync(_database.Db, Start.AddMinutes(-5));
        var evaluation = await service.EvaluateAsync();

        var unlock = Assert.Single(evaluation.Progress, p => p.Definition.Id == "first-session").Unlock;
        Assert.NotNull(unlock);
        Assert.False(unlock.IsHistorical);
        Assert.Equal(["first-session"], (await service.ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task RestoreFromAsync_V7BackupWithOnlyZeroSecondSessions_FirstRealSessionIsCelebrated()
    {
        var backup = Path.Combine(Path.GetDirectoryName(_database.FilePath)!, "zero-v7.db3");
        using (var legacy = new SQLiteConnection(new SQLiteConnectionString(backup,
                   SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true)))
        {
            legacy.CreateTables(CreateFlags.None, typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession),
                typeof(ActiveStudySession), typeof(WeeklyGoal), typeof(WeeklyGoalHistory), typeof(StudyReminder));
            legacy.Insert(new StudySession { GoalId = "goal", StartedAtUtc = Start.UtcDateTime.AddDays(-1), DurationSeconds = 0 });
            legacy.Execute("PRAGMA user_version = 7");
        }

        await using var other = new TestDatabase();
        await other.Db.RestoreFromAsync(backup);
        await AddSessionAsync(other.Db, Start.AddMinutes(-5));

        Assert.Equal(["first-session"], (await NewService(other.Db).ClaimCelebrationsAsync()).AchievementIds);
    }
}
