using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Copias anteriores a la v8 se restauran migradas: tablas de logros, filas singleton y logros reconocidos como históricos.</summary>
public sealed class AchievementMigrationTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private AchievementService NewService() => new(_database.Db, _time, new AchievementEvaluator());

    /// <summary>Crea una copia con el esquema de <paramref name="version"/>, sin tablas posteriores.</summary>
    private string CreateLegacyBackup(int version)
    {
        var path = Path.Combine(Path.GetDirectoryName(_database.FilePath)!, $"legacy-v{version}.db3");
        using var legacy = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true));
        var types = new List<Type> { typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession) };
        if (version >= 2) types.Add(typeof(ActiveStudySession));
        if (version >= 4) types.Add(typeof(WeeklyGoal));
        if (version >= 6) types.Add(typeof(WeeklyGoalHistory));
        legacy.CreateTables(CreateFlags.None, types.ToArray());
        for (var i = 1; i <= 3; i++)
            legacy.Insert(new StudySession { GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-i), DurationSeconds = 60 });
        legacy.Execute($"PRAGMA user_version = {version}");
        return path;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task RestoreFromAsync_LegacyBackup_MigratesToCurrentSchema(int version)
    {
        await NewService().EvaluateAsync(); // el dispositivo ya había incorporado el catálogo
        var backup = CreateLegacyBackup(version);

        await _database.Db.RestoreFromAsync(backup);

        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        // Las filas singleton de perfil y de evaluación existen tras migrar, con su valor inicial.
        var profile = await _database.Db.GetLocalProfileAsync();
        Assert.Equal(1, profile.Id);
        Assert.Equal(string.Empty, profile.Alias);
        var state = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.Equal(1, state.Id);
        // La copia tiene sesiones de más de 0 s: el catálogo no estaba incorporado (0), así que las ganadas son históricas.
        Assert.Equal(0, state.CatalogVersion);
        Assert.Empty(await _database.Db.GetFeaturedAchievementsAsync());
    }
}
