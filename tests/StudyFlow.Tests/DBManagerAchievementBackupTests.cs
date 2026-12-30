using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DBManagerAchievementBackupTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly string _directory = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly FakeTimeProvider _time = new(Now);

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* Carpeta temporal. */ }
    }

    private string TempFile(string name) => Path.Combine(_directory, name);

    private static SQLiteConnection Open(string path) =>
        new(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true));

    private AchievementService NewService() => new(_database.Db, _time, new AchievementEvaluator());

    private Task AddSessionAsync(int daysAgo) => _database.Db.SaveSessionAsync(new StudySession
    {
        GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-daysAgo), DurationSeconds = 60
    });

    [Fact]
    public async Task RestoreFromAsync_V8Backup_RoundTripsAliasFeaturedUnlocksAndConsumedCelebrations()
    {
        await NewService().EvaluateAsync();
        await AddSessionAsync(1);
        var service = NewService();
        await service.EvaluateAsync();
        await service.ClaimCelebrationsAsync();
        await _database.Db.SaveLocalProfileAsync(new LocalProfile { Alias = "Copia" });
        await _database.Db.SaveFeaturedAchievementsAsync(["first-session"]);
        var backup = TempFile("v8.db3");
        await _database.Db.BackupToAsync(backup);

        await _database.Db.SaveLocalProfileAsync(new LocalProfile { Alias = "Actual" });
        await _database.Db.SaveFeaturedAchievementsAsync([]);
        await _database.Db.RestoreFromAsync(backup);

        Assert.Equal("Copia", (await _database.Db.GetLocalProfileAsync()).Alias);
        Assert.Equal(["first-session"], (await _database.Db.GetFeaturedAchievementsAsync()).Select(f => f.AchievementId));
        var unlock = Assert.Single(await _database.Db.GetAchievementUnlocksAsync());
        Assert.False(unlock.IsHistorical);
        Assert.True(unlock.CelebrationConsumed);
        Assert.Empty((await NewService().ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task RestoreFromAsync_PreV8Backup_RecognizesHistoryWithoutCelebrations()
    {
        var backup = TempFile("v7.db3");
        using (var legacy = Open(backup))
        {
            legacy.CreateTables(CreateFlags.None, typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession),
                typeof(ActiveStudySession), typeof(WeeklyGoal), typeof(WeeklyGoalHistory), typeof(StudyReminder));
            for (var i = 1; i <= 3; i++)
                legacy.Insert(new StudySession { GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-i), DurationSeconds = 60 });
            legacy.Execute("PRAGMA user_version = 7");
        }
        await NewService().EvaluateAsync(); // el dispositivo ya había incorporado el catálogo

        await _database.Db.RestoreFromAsync(backup);
        var evaluation = await NewService().EvaluateAsync();

        var streak = Assert.Single(evaluation.Progress, p => p.Definition.Id == "streak-3").Unlock;
        Assert.NotNull(streak);
        Assert.True(streak.IsHistorical);
        Assert.Empty((await NewService().ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task RestoreFromAsync_BackupWithPreviousCatalog_AddsNewAchievementsAsHistorical()
    {
        for (var i = 1; i <= 7; i++) await AddSessionAsync(i);
        await NewService().EvaluateAsync();
        await _database.Db.SaveFeaturedAchievementsAsync(["streak-3"]);
        var backup = TempFile("catalog1.db3");
        await _database.Db.BackupToAsync(backup);
        using (var old = Open(backup))
        {
            old.Execute("DELETE FROM AchievementUnlock WHERE AchievementId = 'streak-7'");
            old.Execute("UPDATE AchievementUnlock SET IsHistorical = 0, CelebrationConsumed = 1");
            old.Execute("UPDATE AchievementEvaluationState SET CatalogVersion = 1");
        }

        await _database.Db.RestoreFromAsync(backup);
        var evaluation = await NewService().EvaluateAsync();

        Assert.True(Assert.Single(evaluation.Progress, p => p.Definition.Id == "streak-7").Unlock!.IsHistorical);
        Assert.False(Assert.Single(evaluation.Progress, p => p.Definition.Id == "streak-3").Unlock!.IsHistorical);
        Assert.Equal(["streak-3"], (await _database.Db.GetFeaturedAchievementsAsync()).Select(f => f.AchievementId));
        Assert.Empty((await NewService().ClaimCelebrationsAsync()).AchievementIds);
    }

    /// <summary>
    /// Caso crítico de la carrera: el snapshot se toma antes de restaurar y el commit después. El producto no ofrece
    /// punto de enganche entre ambas llamadas (DBManager es sellado y <c>AchievementService.EvaluateAsync</c> no lo
    /// expone), así que se reproduce con las mismas operaciones públicas en ese orden. El commit debe descartarse
    /// por cambio de generación y no mezclar el estado anterior con la copia.
    /// Limitación: no se fuerza una pausa dentro de <c>EvaluateAsync</c> ni se prueban sus reintentos.
    /// </summary>
    [Fact]
    public async Task CommitAchievementEvaluationAsync_SnapshotBeforeRestore_DiscardsStaleCommit()
    {
        await NewService().EvaluateAsync();
        var backup = TempFile("empty.db3");
        await _database.Db.BackupToAsync(backup);
        await AddSessionAsync(1);
        var snapshot = await _database.Db.GetAchievementSnapshotAsync();
        var candidates = new[] { new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = Now.UtcDateTime } };
        var generationBefore = _database.Db.DataGeneration;

        await _database.Db.RestoreFromAsync(backup);
        var committed = await _database.Db.CommitAchievementEvaluationAsync(snapshot.Revision, snapshot.Generation, candidates);

        Assert.NotEqual(generationBefore, _database.Db.DataGeneration);
        Assert.Equal(snapshot.Generation + 1, _database.Db.DataGeneration);
        Assert.False(committed);
        Assert.Empty(await _database.Db.GetAchievementUnlocksAsync());

        // Tras restaurar una copia sin sesiones no queda ningún desbloqueo de la sesión actual.
        var after = await NewService().EvaluateAsync();
        Assert.Equal(_database.Db.DataGeneration, after.Generation);
        Assert.All(after.Progress, p => Assert.Equal(0, p.Current));
        Assert.Empty(await _database.Db.GetAchievementUnlocksAsync());
    }
}
