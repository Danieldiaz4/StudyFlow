using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Fila de la sala en curso (<c>ActiveRoomSession</c>, esquema v10): una sola sala, cierre, copias y migración.</summary>
public sealed class DBManagerActiveRoomTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));

    public DBManagerActiveRoomTests() => Directory.CreateDirectory(_directory);

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* Carpeta temporal: el sistema puede retener el archivo unos instantes. */ }
    }

    private string TempFile(string name) => Path.Combine(_directory, name);

    private static ActiveRoomSession Room(string roomId, string goalId = "goal-1") => new()
    {
        RoomId = roomId,
        AccountId = "account-1",
        GoalId = goalId,
        JoinedAtUtc = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc),
        MembershipJson = "[{\"startUtc\":\"2026-11-28T10:00:00Z\"}]",
        RoomPlanJson = "{\"studyMinutes\":25,\"breakMinutes\":5,\"blocks\":2}",
        RunsJson = "[]",
        UpdatedAtUtc = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc)
    };

    private async Task<StudyGoal> SaveGoalAsync(string title, GoalStatus status = GoalStatus.PorEmpezar)
    {
        var topic = new StudyTopic { Name = "Tema " + title };
        var goal = new StudyGoal { TopicId = topic.Id, Title = title, Status = status, EstimatedMinutes = 45, Priority = GoalPriority.Alta };
        await _database.Db.SaveGoalAsync(goal, topic);
        return goal;
    }

    [Fact]
    public async Task MigrationFromV9_KeepsExistingDataAndCreatesTheTable()
    {
        var goal = await SaveGoalAsync("Álgebra", GoalStatus.EnProgreso);
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 600 });
        // Una BD v9 sin la tabla de la sala: se simula quitándola y bajando la versión por SQL directo.
        _database.ExecuteRaw($"DROP TABLE {nameof(ActiveRoomSession)}");
        _database.ExecuteRaw("PRAGMA user_version = 9");

        var reopened = new DBManager(_database.FilePath);

        Assert.Null(await reopened.GetActiveRoomSessionAsync());
        Assert.Equal(DBManager.SchemaVersion, await reopened.GetSchemaVersionAsync());
        Assert.Single(await reopened.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal("Álgebra", (await reopened.GetGoalAsync(goal.Id))!.Title);
    }

    [Fact]
    public async Task Save_DifferentRoomId_ReplacesThePreviousRoom()
    {
        await _database.Db.SaveActiveRoomSessionAsync(Room("room-old"));

        await _database.Db.SaveActiveRoomSessionAsync(Room("room-new"));

        await _database.Db.InitializeAsync();
        using var raw = new SQLiteConnection(new SQLiteConnectionString(_database.FilePath, SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: true));
        Assert.Equal(1, raw.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(ActiveRoomSession)}"));
        Assert.Equal("room-new", (await _database.Db.GetActiveRoomSessionAsync())!.RoomId);
    }

    [Fact]
    public async Task Finish_WithDuration_InsertsTheSessionMovesGoalToProgressAndDeletesTheRow()
    {
        var goal = await SaveGoalAsync("Cálculo");
        await _database.Db.SaveActiveRoomSessionAsync(Room("room-1", goal.Id));
        var start = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

        await _database.Db.FinishActiveRoomSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = start, DurationSeconds = 900 });

        var session = Assert.Single(await _database.Db.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal(900, session.DurationSeconds);
        Assert.Equal(GoalStatus.EnProgreso, (await _database.Db.GetGoalAsync(goal.Id))!.Status);
        Assert.Null(await _database.Db.GetActiveRoomSessionAsync());
    }

    [Fact]
    public async Task Backup_DoesNotContainTheActiveRoom()
    {
        await _database.Db.SaveActiveRoomSessionAsync(Room("room-1"));
        var path = TempFile("copia.db3");

        await _database.Db.BackupToAsync(path);

        using var raw = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadOnly, storeDateTimeAsTicks: true));
        Assert.Equal(0, raw.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(ActiveRoomSession)}"));
        Assert.NotNull(await _database.Db.GetActiveRoomSessionAsync());
    }

    [Fact]
    public async Task Restore_BackupWithRoomRowInjected_LeavesTheRoomEmpty()
    {
        var goal = await SaveGoalAsync("Copia");
        var path = TempFile("con-sala.db3");
        await _database.Db.BackupToAsync(path);
        // Copia v10 con una fila de sala escrita a mano (como si viniera de otra instalación).
        using (var raw = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: true)))
        {
            raw.Insert(Room("room-foreign", goal.Id));
        }

        await _database.Db.RestoreFromAsync(path);

        Assert.Null(await _database.Db.GetActiveRoomSessionAsync());
        Assert.Equal("Copia", (await _database.Db.GetGoalAsync(goal.Id))!.Title);
    }
}
