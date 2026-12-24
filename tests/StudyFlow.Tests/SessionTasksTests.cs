using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Tareas de la sesión (<c>SessionTasks</c>, esquema v11): qué se liga a la sesión, copias y migración.</summary>
public sealed class SessionTasksTests : IAsyncDisposable
{
    private const string Goal = "goal-1";
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private async Task<SessionTasksModel> CreateAsync(params string[] titles)
    {
        var model = new SessionTasksModel(_database.Db, _time, NullLogger.Instance);
        await model.LoadAsync(Goal);
        foreach (var title in titles)
        {
            model.NewTitle = title;
            await model.AddCommand.ExecuteAsync();
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        return model;
    }

    [Fact]
    public async Task FinishSession_SomeTasksDone_LinksThemAndKeepsTheRestOpen()
    {
        var model = await CreateAsync("Joins", "  Vistas ", "Índices");
        model.Items[0].IsDone = true;
        model.Items[2].IsDone = true;
        model.Items[2].IsDone = false;
        Assert.Equal("1 de 3 completadas", model.ProgressLabel);
        await model.FlushAsync();
        var session = new StudySession { GoalId = Goal, StartedAtUtc = _time.GetUtcNow().UtcDateTime, DurationSeconds = 60 };

        await _database.Db.FinishActiveSessionAsync(session);
        // Desde una lista sin recargar, quitar una tarea ya guardada no la borra del historial.
        await model.Items[0].RemoveCommand.ExecuteAsync();
        await model.LoadAsync(Goal);

        Assert.Equal(["Joins"], session.CompletedTasks);
        Assert.Equal(["Vistas", "Índices"], model.Items.Select(i => i.Title));
        Assert.Equal(["Joins"], Assert.Single(await _database.Db.GetSessionsForGoalAsync(Goal)).CompletedTasks);
    }

    [Fact]
    public async Task AddCommand_LimitReached_ShowsMessageAndKeepsTheText()
    {
        var model = await CreateAsync([.. Enumerable.Range(1, SessionTask.MaxOpenPerGoal + 1).Select(i => $"t{i}")]);

        Assert.Equal(SessionTask.MaxOpenPerGoal, model.Items.Count);
        Assert.True(model.HasMessage);
        Assert.Equal($"t{SessionTask.MaxOpenPerGoal + 1}", model.NewTitle);
    }

    [Fact]
    public async Task MigrationFromV10_KeepsSessionsAndCreatesTheTable()
    {
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = Goal, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 600 });
        _database.ExecuteRaw("DROP TABLE SessionTasks");
        _database.ExecuteRaw("PRAGMA user_version = 10");

        var reopened = new DBManager(_database.FilePath);

        Assert.Empty(await reopened.GetOpenSessionTasksAsync(Goal));
        Assert.Single(await reopened.GetSessionsForGoalAsync(Goal));
        Assert.Equal(DBManager.SchemaVersion, await reopened.GetSchemaVersionAsync());
    }

    [Fact]
    public async Task BackupAndRestore_OpenAndCompletedTasks_ComeBack()
    {
        var model = await CreateAsync("Hecha", "Abierta");
        model.Items[0].IsDone = true;
        await model.FlushAsync();
        await _database.Db.FinishActiveSessionAsync(new StudySession { GoalId = Goal, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 60 });
        var backup = _database.FilePath + ".copia";
        await _database.Db.BackupToAsync(backup);
        await _database.Db.DeleteSessionTaskAsync(model.Items[1].Id);

        await _database.Db.RestoreFromAsync(backup);
        File.Delete(backup);

        Assert.Equal("Abierta", Assert.Single(await _database.Db.GetOpenSessionTasksAsync(Goal)).Title);
        Assert.Equal(["Hecha"], Assert.Single(await _database.Db.GetSessionsForGoalAsync(Goal)).CompletedTasks);
    }
}
