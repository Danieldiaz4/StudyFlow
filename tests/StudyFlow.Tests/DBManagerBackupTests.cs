using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DBManagerBackupTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));

    public DBManagerBackupTests() => Directory.CreateDirectory(_directory);

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* El sistema puede retener el archivo unos instantes; es una carpeta temporal. */ }
    }

    private string TempFile(string name) => Path.Combine(_directory, name);

    // Conexión aparte y sin pool para preparar archivos o tocar la BD por debajo de DBManager.
    private static SQLiteConnection Open(string path) =>
        new(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true));

    private async Task<StudyGoal> SaveGoalAsync(DBManager db, string topicName, string title, GoalStatus status = GoalStatus.PorEmpezar)
    {
        var topic = new StudyTopic { Name = topicName };
        var goal = new StudyGoal { TopicId = topic.Id, Title = title, Status = status, EstimatedMinutes = 45, Priority = GoalPriority.Alta };
        await db.SaveGoalAsync(goal, topic);
        return goal;
    }

    // Copia de otra instalación: una BD con sus propios datos, cerrada.
    private async Task<string> CreateBackupWithGoalAsync(string title)
    {
        var other = new TestDatabase();
        try
        {
            var goal = await SaveGoalAsync(other.Db, "Otro tema", title);
            await other.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 600 });
            var path = TempFile($"{Guid.NewGuid():N}.db3");
            await other.Db.BackupToAsync(path);
            return path;
        }
        finally { await other.DisposeAsync(); }
    }

    [Fact]
    public async Task GetSessionsForExportAsync_DeletedGoalAndTopic_ReturnsNullNamesSortedByStartInUtc()
    {
        var start = new DateTime(2026, 10, 12, 8, 0, 0, DateTimeKind.Utc);
        var kept = await SaveGoalAsync(_database.Db, "C#", "async/await");
        var orphanTopic = await SaveGoalAsync(_database.Db, "SQL", "JOIN");
        var deleted = await SaveGoalAsync(_database.Db, "Git", "rebase");
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = kept.Id, StartedAtUtc = start.AddHours(2), DurationSeconds = 120, Notes = "nota" });
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = deleted.Id, StartedAtUtc = start, DurationSeconds = 60 });
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = orphanTopic.Id, StartedAtUtc = start.AddHours(1), DurationSeconds = 90 });
        await _database.Db.DeleteGoalAsync(deleted);
        using (var connection = Open(_database.FilePath))
            connection.Execute("DELETE FROM StudyTopic WHERE Id = ?", orphanTopic.TopicId);

        var rows = await _database.Db.GetSessionsForExportAsync();

        Assert.Equal([start, start.AddHours(1), start.AddHours(2)], rows.Select(r => r.StartedAtUtc));
        Assert.All(rows, r => Assert.Equal(DateTimeKind.Utc, r.StartedAtUtc.Kind));
        Assert.Equal([null, "JOIN", "async/await"], rows.Select(r => r.GoalTitle));
        Assert.Equal([null, null, "C#"], rows.Select(r => r.TopicName));
        Assert.Equal(deleted.Id, rows[0].GoalId);
        Assert.Equal([60, 90, 120], rows.Select(r => r.DurationSeconds));
        Assert.Equal("nota", rows[2].Notes);
    }

    [Fact]
    public async Task BackupToAsync_ExistingDestination_CopiesDataAndSchemaVersion()
    {
        var goal = await SaveGoalAsync(_database.Db, "C#", "LINQ");
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 60 });
        var destination = TempFile("copia.db3");
        await File.WriteAllTextAsync(destination, "antiguo", TestContext.Current.CancellationToken);

        await _database.Db.BackupToAsync(destination);

        Assert.Equal(new BackupInfo(DBManager.SchemaVersion, 1, 1, 1), await DBManager.InspectBackupAsync(destination));
        using var copy = Open(destination);
        Assert.Equal("LINQ", copy.ExecuteScalar<string>("SELECT Title FROM StudyGoal"));
        // La BD original sigue abierta y usable.
        Assert.Single(await _database.Db.GetGoalsAsync());
    }

    [Fact]
    public async Task InspectBackupAsync_NewerVersion_ThrowsNewerVersion()
    {
        var path = TempFile("nueva.db3");
        using (var connection = Open(path))
        {
            connection.CreateTables<StudyTopic, StudyGoal, StudySession>();
            connection.Execute($"PRAGMA user_version = {DBManager.SchemaVersion + 1}");
        }

        var error = await Assert.ThrowsAsync<InvalidBackupException>(() => DBManager.InspectBackupAsync(path));

        Assert.Equal(InvalidBackupReason.NewerVersion, error.Reason);
    }

    [Fact]
    public async Task InspectBackupAsync_ValidBackup_ReturnsCountsAndReleasesFile()
    {
        var path = await CreateBackupWithGoalAsync("copia");

        var info = await DBManager.InspectBackupAsync(path);

        Assert.Equal(new BackupInfo(DBManager.SchemaVersion, 1, 1, 1), info);
        File.Delete(path); // Falla en Windows si la conexión de solo lectura siguiera abierta.
    }

    private string[] RestoreTempFiles() =>
        Directory.GetFiles(Path.GetDirectoryName(_database.FilePath)!, DBManager.FileName + ".restore-*");

    // Copia creada a mano con las tablas indicadas y la versión dada.
    private string CreateRawBackup(string name, int version, Action<SQLiteConnection> build)
    {
        var path = TempFile(name);
        using var connection = Open(path);
        build(connection);
        connection.Execute($"PRAGMA user_version = {version}");
        return path;
    }

    private string CreateV6Backup(string name, params string[] goalTitles) => CreateRawBackup(name, 6, connection =>
    {
        connection.CreateTables<StudyTopic, StudyGoal, StudySession>();
        connection.CreateTables<ActiveStudySession, WeeklyGoal, WeeklyGoalHistory>();
        connection.InsertAll(goalTitles.Select(t => new StudyGoal { Title = t }));
    });

    [Fact]
    public async Task RestoreFromAsync_ValidBackup_ReplacesDataAndLeavesNoTempFiles()
    {
        await SaveGoalAsync(_database.Db, "C#", "actual");
        var backup = await CreateBackupWithGoalAsync("restaurado");

        await _database.Db.RestoreFromAsync(backup);

        Assert.Equal(1, _database.Db.DataGeneration);
        Assert.Equal("restaurado", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
        Assert.Single(await _database.Db.GetSessionsForExportAsync());
        Assert.Empty(RestoreTempFiles());
        Assert.True(File.Exists(backup));
        // Sigue aceptando escrituras con la misma instancia.
        await SaveGoalAsync(_database.Db, "C#", "nuevo");
        Assert.Equal(2, (await _database.Db.GetGoalsAsync()).Count);
    }

    [Fact]
    public async Task RestoreFromAsync_ConcurrentReads_AllLaterReadsSeeRestoredData()
    {
        for (var i = 0; i < 20; i++) await SaveGoalAsync(_database.Db, "C#", $"actual {i}");
        var backup = await CreateBackupWithGoalAsync("restaurado");
        using var stop = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            var reads = 0;
            while (!stop.IsCancellationRequested)
            {
                var goals = await _database.Db.GetGoalsAsync();
                // Nunca un estado intermedio: o todos los datos anteriores o solo los restaurados.
                Assert.True(goals.Count == 20 || (goals.Count == 1 && goals[0].Title == "restaurado"), $"Lectura inconsistente: {goals.Count}");
                reads++;
            }
            return reads;
        })).ToList();

        await Task.Delay(20, TestContext.Current.CancellationToken);
        await _database.Db.RestoreFromAsync(backup);
        var afterRestore = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _database.Db.GetGoalsAsync()));
        await stop.CancelAsync();
        var reads = await Task.WhenAll(readers);

        Assert.All(afterRestore, goals => Assert.Equal("restaurado", Assert.Single(goals).Title));
        Assert.All(reads, count => Assert.True(count > 0));
        Assert.Equal("restaurado", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
    }

    [Fact]
    public async Task RestoreFromAsync_OldVersionBackup_MigratesToCurrentSchema()
    {
        var path = CreateV6Backup("v6.db3", "de la v6");

        await _database.Db.RestoreFromAsync(path);

        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        Assert.Equal("de la v6", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
        await _database.Db.SaveReminderAsync(new StudyReminder());
        Assert.Single(await _database.Db.GetRemindersAsync());
    }

    [Fact]
    public async Task RestoreFromAsync_BackupWithActiveSession_RemovesActiveSession()
    {
        var other = new TestDatabase();
        var backup = TempFile("con-sesion.db3");
        try
        {
            var goal = await SaveGoalAsync(other.Db, "C#", "en curso");
            await other.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow });
            await other.Db.BackupToAsync(backup);
        }
        finally { await other.DisposeAsync(); }

        await _database.Db.RestoreFromAsync(backup);

        Assert.Null(await _database.Db.GetActiveSessionAsync());
        Assert.Equal(GoalStatus.EnProgreso, Assert.Single(await _database.Db.GetGoalsAsync()).Status);
    }

    [Fact]
    public async Task RestoreFromAsync_MigrationFails_ThrowsInvalidBackupAndKeepsCurrentDataUsable()
    {
        await SaveGoalAsync(_database.Db, "C#", "actual");
        // Pasa la validación, pero el paso v3 de la migración necesita la columna Status, que esta copia v2 no tiene.
        var path = CreateRawBackup("rota.db3", 2, connection =>
        {
            connection.Execute("CREATE TABLE StudyGoal (Id varchar PRIMARY KEY, TopicId varchar, Title varchar)");
            connection.CreateTables<StudyTopic, StudySession, ActiveStudySession>();
        });

        var error = await Assert.ThrowsAsync<InvalidBackupException>(() => _database.Db.RestoreFromAsync(path));

        Assert.Equal(InvalidBackupReason.NotStudyFlow, error.Reason);
        Assert.IsType<SQLiteException>(error.InnerException);
        Assert.Equal(0, _database.Db.DataGeneration);
        Assert.Equal("actual", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
        Assert.Equal(DBManager.SchemaVersion, await _database.Db.GetSchemaVersionAsync());
        await SaveGoalAsync(_database.Db, "C#", "después");
        Assert.Equal(2, (await _database.Db.GetGoalsAsync()).Count);
        Assert.Empty(RestoreTempFiles());
    }
}
