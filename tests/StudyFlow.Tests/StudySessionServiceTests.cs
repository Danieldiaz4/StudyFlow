using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class StudySessionServiceTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakePomodoroAlertPlatform _alerts = new();
    private readonly StudySessionService _service;
    private readonly StudyGoal _goal = new() { Title = "async/await" };

    public StudySessionServiceTests() => _service = Create(_database.Db);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudySessionService Create(DBManager db) => new(db, _time, _alerts, NullLogger<StudySessionService>.Instance);

    /// <summary>Simula que el sistema cerró la app: un servicio nuevo sobre la misma BD.</summary>
    private async Task<StudySessionService> RestartAppAsync()
    {
        var restarted = Create(_database.Db);
        await restarted.RestoreAsync();
        return restarted;
    }

    [Fact]
    public async Task SelectGoal_OtherGoalWhileStarted_Throws()
    {
        _service.SelectGoal(_goal);
        await _service.StartAsync();

        Assert.Throws<InvalidOperationException>(() => _service.SelectGoal(new StudyGoal { Title = "otro" }));
        Assert.Same(_goal, _service.Goal);
    }

    [Fact]
    public async Task StartBreakAsync_FreeSession_ExcludesTheBreakAndAlertsAtItsEnd()
    {
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _time.Advance(StudySessionService.BreakSuggestionAfter);
        Assert.True(_service.ShouldSuggestBreak);

        _alerts.ScheduleError = new InvalidOperationException("Sin permiso");
        await _service.StartBreakAsync();
        Assert.True(_service.AlertsUnavailable);
        // Permiso concedido en Ajustes durante el descanso.
        _alerts.ScheduleError = null;
        await _service.RefreshAlertsIfStaleAsync();

        Assert.Equal(_time.GetUtcNow() + _service.Pomodoro.Break, Assert.Single(_alerts.Pending).At);
        _time.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(TimeSpan.Zero, _service.BreakRemaining);
        await _service.TogglePauseAsync();
        Assert.Null(_service.BreakRemaining);
        Assert.False(_service.ShouldSuggestBreak);
        Assert.Empty(_alerts.Pending);
        Assert.Equal(StudySessionService.BreakSuggestionAfter, _service.Studied);
    }

    [Fact]
    public async Task Elapsed_WithPause_ExcludesPausedTime()
    {
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await _service.TogglePauseAsync();
        _time.Advance(TimeSpan.FromMinutes(10));
        await _service.TogglePauseAsync();
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(TimeSpan.FromMinutes(6), _service.Elapsed);
        Assert.True(_service.IsRunning);
    }

    [Fact]
    public async Task FinishAsync_RunningSession_SavesSessionAndResets()
    {
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _service.Note = "  repaso de Task  ";
        _time.Advance(TimeSpan.FromSeconds(90));

        var saved = await _service.FinishAsync();

        Assert.Equal(90, saved.DurationSeconds);
        Assert.Equal("repaso de Task", saved.Notes);
        Assert.Equal(Start.UtcDateTime, saved.StartedAtUtc);
        Assert.Single(await _database.Db.GetSessionsForGoalAsync(_goal.Id));
        Assert.Null(await _database.Db.GetActiveSessionAsync());
        Assert.False(_service.HasStarted);
        Assert.Equal(TimeSpan.Zero, _service.Elapsed);
        Assert.Empty(_service.Note);
    }

    [Fact]
    public async Task FinishAsync_SaveFails_KeepsSessionRunning()
    {
        var service = Create(TestDatabase.CreateBroken());
        service.SelectGoal(_goal);
        await Assert.ThrowsAnyAsync<Exception>(service.StartAsync);
        _time.Advance(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAnyAsync<Exception>(() => service.FinishAsync());

        Assert.True(service.HasStarted);
        Assert.Equal(Start, service.RunningSince);
        Assert.False(service.IsFinishing);
        Assert.Equal(TimeSpan.FromSeconds(30), service.Elapsed);
    }

    [Fact]
    public async Task Elapsed_ClockMovedBackwards_NeverNegative()
    {
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(-5));

        Assert.Equal(TimeSpan.Zero, _service.Elapsed);
    }

    [Fact]
    public async Task StartAsync_StartsClockBeforeSaving_AndStoresActiveSession()
    {
        _service.SelectGoal(_goal);

        var saving = _service.StartAsync();
        var startedBeforeSaving = _service.IsRunning;
        await saving;

        Assert.True(startedBeforeSaving);
        var active = await _database.Db.GetActiveSessionAsync();
        Assert.NotNull(active);
        Assert.Equal(_goal.Id, active.GoalId);
        Assert.Equal(Start.UtcDateTime, active.RunningSinceUtc);
    }

    [Fact]
    public async Task RestoreAsync_AppClosedWhileRunning_KeepsCountingFromDatabase()
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await _service.TogglePauseAsync();
        await _service.TogglePauseAsync();
        _time.Advance(TimeSpan.FromMinutes(3));

        var restarted = await RestartAppAsync();

        Assert.True(restarted.HasStarted);
        Assert.True(restarted.IsRunning);
        Assert.Equal(_goal.Id, restarted.Goal?.Id);
        Assert.Equal("async/await", restarted.Goal?.Title);
        Assert.Equal(TimeSpan.FromMinutes(8), restarted.Elapsed);
        var saved = await restarted.FinishAsync();
        Assert.Equal(Start.UtcDateTime, saved.StartedAtUtc);
        Assert.Equal(480, saved.DurationSeconds);
    }

    [Fact]
    public async Task RestoreAsync_AppClosedWhilePaused_KeepsPausedTime()
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await _service.TogglePauseAsync();
        _time.Advance(TimeSpan.FromHours(2));

        var restarted = await RestartAppAsync();

        Assert.True(restarted.HasStarted);
        Assert.False(restarted.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(5), restarted.Elapsed);
    }

    [Fact]
    public async Task Note_TypingDuringSession_IsSavedAfterDelay()
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SelectGoal(_goal);
        await _service.StartAsync();

        _service.Note = "apun";
        _service.Note = "apuntes";
        var savedTooEarly = (await _database.Db.GetActiveSessionAsync())?.Notes;
        _time.Advance(StudySessionService.NoteSaveDelay);
        await _service.WhenNoteSavedAsync();

        Assert.Equal(string.Empty, savedTooEarly);
        Assert.Equal("apuntes", (await _database.Db.GetActiveSessionAsync())?.Notes);
        Assert.Equal("apuntes", (await RestartAppAsync()).Note);
    }

    [Fact]
    public async Task RestoreAsync_GoalDeleted_DiscardsActiveSession()
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SelectGoal(_goal);
        await _service.StartAsync();
        await _database.Db.DeleteGoalAsync(_goal);

        var restarted = await RestartAppAsync();

        Assert.False(restarted.HasStarted);
        Assert.Null(restarted.Goal);
        Assert.Null(await _database.Db.GetActiveSessionAsync());
    }

    [Fact]
    public async Task FinishAsync_WritesStillPending_DoesNotRecreateActiveSession()
    {
        _service.SelectGoal(_goal);
        var starting = _service.StartAsync();
        _service.Note = "apuntes";
        var pausing = _service.TogglePauseAsync();

        await _service.FinishAsync();
        _time.Advance(StudySessionService.NoteSaveDelay);
        await Task.WhenAll(starting, pausing, _service.WhenNoteSavedAsync());

        Assert.Null(await _database.Db.GetActiveSessionAsync());
        Assert.Single(await _database.Db.GetSessionsForGoalAsync(_goal.Id));
    }

    [Fact]
    public async Task RestoreAsync_SessionStartedMeanwhile_DoesNotOverwriteIt()
    {
        var oldGoal = new StudyGoal { Title = "antiguo" };
        await _database.Db.SaveGoalAsync(oldGoal);
        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = oldGoal.Id });

        _service.SelectGoal(_goal);
        await _service.StartAsync();
        await _service.RestoreAsync();

        Assert.Same(_goal, _service.Goal);
        Assert.Equal(_goal.Id, (await _database.Db.GetActiveSessionAsync())?.GoalId);
    }

    [Theory]
    [InlineData(GoalStatus.Completado)]
    [InlineData(GoalStatus.Archivado)]
    public async Task StartAsync_GoalNotActive_DoesNotStart(GoalStatus status)
    {
        _goal.Status = status;
        _service.SelectGoal(_goal);

        await _service.StartAsync();

        Assert.False(_service.CanStart);
        Assert.False(_service.HasStarted);
        Assert.Null(await _database.Db.GetActiveSessionAsync());
        Assert.Equal(status, _goal.Status);
    }

    private async Task StartPomodoroAsync(PomodoroPlan? plan = null)
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SetMode(SessionMode.Pomodoro, plan ?? PomodoroPlan.Default);
        _service.SelectGoal(_goal);
        await _service.StartAsync();
    }

    [Fact]
    public async Task FreeDuration_PausedAndAppClosed_KeepsCountdownAndCountsExtraTime()
    {
        await _database.Db.SaveGoalAsync(_goal);
        _service.SelectGoal(_goal);
        _service.SetFreeMinutes(50);
        await _service.StartAsync();
        Assert.Equal(Start.AddMinutes(50), Assert.Single(_alerts.Pending).At);
        _time.Advance(TimeSpan.FromMinutes(20));
        await _service.TogglePauseAsync();
        Assert.Empty(_alerts.Pending);
        Assert.Null(_service.NextAlertAt);
        _time.Advance(TimeSpan.FromMinutes(10));
        await _service.TogglePauseAsync();

        var restarted = await RestartAppAsync();

        // La pausa de 10 min retrasa el final.
        Assert.Equal(TimeSpan.FromMinutes(50), restarted.FreeDuration);
        Assert.Equal(Start.AddMinutes(60), restarted.NextAlertAt);
        Assert.Equal(Start.AddMinutes(60), Assert.Single(_alerts.Pending).At);
        _time.Advance(TimeSpan.FromMinutes(45));
        Assert.True(restarted.IsRunning);
        Assert.False(restarted.ShouldSuggestBreak);
        Assert.Equal(65 * 60, (await restarted.FinishAsync()).DurationSeconds);
    }

    [Fact]
    public async Task Studied_PomodoroDuringSecondBlock_ExcludesBreak()
    {
        await StartPomodoroAsync();
        _time.Advance(TimeSpan.FromMinutes(32));

        Assert.Equal(TimeSpan.FromMinutes(32), _service.Elapsed);
        Assert.Equal(TimeSpan.FromMinutes(27), _service.Studied);
        var position = Assert.NotNull(_service.PomodoroPosition);
        Assert.Equal(PomodoroPhase.Estudio, position.Phase);
        Assert.Equal(2, position.Block);
        Assert.Equal(1, position.CompletedBlocks);
    }

    [Fact]
    public async Task FinishAsync_PomodoroInBreak_SavesOnlyStudyTime()
    {
        await StartPomodoroAsync();
        _time.Advance(TimeSpan.FromMinutes(28));

        var saved = await _service.FinishAsync();

        Assert.Equal(25 * 60, saved.DurationSeconds);
    }

    [Fact]
    public async Task TogglePauseAsync_Pomodoro_CancelsAndReschedulesFromResume()
    {
        await StartPomodoroAsync();
        _time.Advance(TimeSpan.FromMinutes(10));
        await _service.TogglePauseAsync();
        var pendingWhilePaused = _alerts.Pending;
        _time.Advance(TimeSpan.FromMinutes(7));

        await _service.TogglePauseAsync();

        Assert.Empty(pendingWhilePaused);
        // Quedaban 15 min del bloque al pausar: el aviso se retrasa lo que duró la pausa.
        Assert.Equal(Start.AddMinutes(32), _alerts.Pending[0].At);
    }

    [Fact]
    public async Task RestoreAsync_AppClosedDuringPomodoro_KeepsModeAndReschedulesAlerts()
    {
        await StartPomodoroAsync(new PomodoroPlan(50, 10));
        _time.Advance(TimeSpan.FromMinutes(55));
        var scheduledBefore = _alerts.Scheduled.Count;

        var restarted = await RestartAppAsync();

        Assert.Equal(SessionMode.Pomodoro, restarted.Mode);
        Assert.Equal(new PomodoroPlan(50, 10), restarted.Pomodoro);
        Assert.Equal(PomodoroPhase.Descanso, restarted.PomodoroPosition?.Phase);
        Assert.Equal(scheduledBefore + 1, _alerts.Scheduled.Count);
        Assert.Equal(Start.AddMinutes(60), _alerts.Pending[0].At);
        Assert.Equal(50 * 60, (await restarted.FinishAsync()).DurationSeconds);
    }

    [Theory]
    [InlineData(1, 1, 16)]
    [InlineData(50, 10, 8)]
    [InlineData(180, 60, 2)]
    public async Task StartAsync_Pomodoro_SchedulesAboutFourHoursCappedByPlatform(int study, int rest, int expected)
    {
        await StartPomodoroAsync(new PomodoroPlan(study, rest));

        Assert.Equal(expected, _alerts.Pending.Count);
        Assert.Equal([true], _alerts.PermissionRequested);
    }
}
