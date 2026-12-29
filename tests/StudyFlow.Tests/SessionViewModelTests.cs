using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class SessionViewModelTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeHapticService _haptics = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly FakePreferences _preferences = new();
    private readonly FakePomodoroAlertPlatform _alerts = new();
    private readonly PomodoroSettingsService _settings;
    private readonly StudySessionService _session;
    private readonly StudyGoal _goal = new() { Title = "LINQ" };

    public SessionViewModelTests()
    {
        _settings = new PomodoroSettingsService(_preferences);
        _session = new StudySessionService(_database.Db, _time, _alerts, NullLogger<StudySessionService>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private SessionViewModel Create(StudyGoal? goal)
    {
        var viewModel = CreateFor(_database.Db, _session);
        if (goal is not null) viewModel.ApplyQueryAttributes(new Dictionary<string, object> { [SessionViewModel.GoalParameter] = goal });
        return viewModel;
    }

    private readonly FakeNavigationService _navigation = new();
    private readonly KeyboardShortcutDispatcher _shortcuts = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();

    private SessionViewModel CreateFor(DBManager db, StudySessionService session, StudyStatsService? stats = null)
    {
        var achievements = new AchievementService(db, _time, new AchievementEvaluator());
        return new(db, session, _settings, _alerts, _dialogs, _haptics, _time, NullLogger<SessionViewModel>.Instance,
            achievements, _navigation, _announcer, new CelebrationInbox(achievements), _shortcuts, stats ?? new StudyStatsService(db, _time));
    }

    /// <summary>Abre la pantalla de <paramref name="goal"/> con el modo Pomodoro guardado.</summary>
    private async Task<SessionViewModel> CreatePomodoroAsync(StudyGoal goal, int studyMinutes = 25, int breakMinutes = 5)
    {
        _settings.SaveMode(SessionMode.Pomodoro);
        _settings.SavePlan(studyMinutes, breakMinutes);
        var viewModel = Create(goal);
        await viewModel.InitializeAsync();
        return viewModel;
    }

    [Fact]
    public async Task FocusShortcut_ActiveSession_EscapeReturnsToDetailsBeforeNavigating()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        Assert.False(_shortcuts.Dispatch(KeyboardShortcut.ToggleFocus));
        await viewModel.StartCommand.ExecuteAsync();
        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.ToggleFocus));
        Assert.False(viewModel.ShowSessionDetails);
        Assert.True(viewModel.KeepScreenOn);
        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.GoBack));
        Assert.True(viewModel.ShowSessionDetails);
        Assert.False(viewModel.KeepScreenOn);
        Assert.False(_shortcuts.Dispatch(KeyboardShortcut.GoBack));
        Assert.True(viewModel.IsRunning);
        viewModel.Suspend();
    }

    [Fact]
    public async Task FocusMode_PauseResumeAndSuspend_KeepsScreenOnOnlyWhileRunningAndVisible()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        Assert.False(viewModel.KeepScreenOn);
        viewModel.ToggleFocusCommand.Execute(null);
        await viewModel.PauseCommand.ExecuteAsync();
        Assert.True(viewModel.IsFocusMode);
        Assert.False(viewModel.KeepScreenOn);
        await viewModel.PauseCommand.ExecuteAsync();
        Assert.True(viewModel.KeepScreenOn);
        viewModel.Suspend();
        Assert.False(viewModel.IsFocusMode);
        Assert.False(viewModel.KeepScreenOn);
        Assert.False(_shortcuts.Dispatch(KeyboardShortcut.ToggleFocus));
    }

    private readonly FakeAlertSoundPlatform _player = new();

    private SessionViewModel CreateWithScenes(bool isSupported = true)
    {
        var achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        var sounds = new SessionSoundService(_session, new SoundSettingsService(_preferences), _player, new AppForeground(_time), _time,
            NullLogger<SessionSoundService>.Instance);
        var viewModel = new SessionViewModel(_database.Db, _session, _settings, _alerts, _dialogs, _haptics, _time, NullLogger<SessionViewModel>.Instance,
            achievements, _navigation, _announcer, new CelebrationInbox(achievements), _shortcuts, new StudyStatsService(_database.Db, _time),
            sounds, new FocusSettingsService(_preferences), new FakeFocusScreenPlatform { IsSupported = isSupported });
        viewModel.ApplyQueryAttributes(new Dictionary<string, object> { [SessionViewModel.GoalParameter] = _goal });
        return viewModel;
    }

    [Fact]
    public async Task FocusScene_Black_IsRememberedAndReleasesTheScreenOnEveryExit()
    {
        var viewModel = CreateWithScenes();
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        viewModel.ToggleFocusCommand.Execute(null);
        viewModel.SelectSceneCommand.Execute(FocusScene.Black);
        // La pantalla se puede apagar; el equipo no se suspende.
        Assert.Equal((true, false, true), (viewModel.IsBlackScreen, viewModel.KeepScreenOn, viewModel.KeepSystemAwake));

        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.Pause));
        Assert.Equal((true, false), (viewModel.IsBlackScreen, viewModel.KeepSystemAwake));
        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.Resume));
        Assert.Equal([SoundSettingsService.PauseFile, SoundSettingsService.ResumeFile], _player.Played.Select(tone => tone.FileName));

        // El descanso enseña su cuenta atrás en el reloj y al reanudar vuelve el negro.
        await viewModel.TakeBreakCommand.ExecuteAsync();
        Assert.Equal((FocusScene.Clock, false), (viewModel.Scene, viewModel.IsBlackScreen));
        await viewModel.PauseCommand.ExecuteAsync();
        Assert.True(viewModel.IsBlackScreen);

        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.GoBack));
        Assert.Equal((false, false), (viewModel.IsBlackScreen, viewModel.KeepSystemAwake));
        viewModel.ToggleFocusCommand.Execute(null);
        Assert.True(viewModel.IsBlackScreen);
        viewModel.Suspend();
        Assert.Equal((false, false), (viewModel.IsBlackScreen, viewModel.KeepSystemAwake));

        var reopened = CreateWithScenes();
        await reopened.InitializeAsync();
        reopened.ToggleFocusCommand.Execute(null);
        Assert.True(reopened.IsBlackScreen);
        await reopened.FinishCommand.ExecuteAsync();
        Assert.Equal((false, false), (reopened.IsBlackScreen, reopened.KeepSystemAwake));
        reopened.Suspend();
    }

    [Fact]
    public async Task FocusScene_UnsupportedPlatform_AlwaysShowsTheClock()
    {
        new FocusSettingsService(_preferences).Scene = FocusScene.Black;
        var viewModel = CreateWithScenes(isSupported: false);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        viewModel.ToggleFocusCommand.Execute(null);

        Assert.Equal((false, FocusScene.Clock, true), (viewModel.ShowSceneSelector, viewModel.Scene, viewModel.KeepScreenOn));
        viewModel.Suspend();
    }

    [Fact]
    public async Task FocusMode_PomodoroBreak_ChangesTintAndExitsOnFinish()
    {
        var viewModel = await CreatePomodoroAsync(_goal);
        await viewModel.StartCommand.ExecuteAsync();
        viewModel.ToggleFocusCommand.Execute(null);
        Assert.False(viewModel.IsBreak);
        _time.Advance(TimeSpan.FromMinutes(26));
        await WaitUntilAsync(() => viewModel.IsBreak);
        Assert.True(viewModel.KeepScreenOn);
        await viewModel.FinishCommand.ExecuteAsync();
        Assert.False(viewModel.IsBreak);
        Assert.False(viewModel.KeepScreenOn);
        Assert.True(viewModel.ShowSessionDetails);
        Assert.True(viewModel.IsSummaryVisible);
        viewModel.Suspend();
    }

    [Fact]
    public async Task FreeSession_LongStretchThenBreak_GuidesTheBreakAndAnnouncesItsEnd()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        Assert.False(viewModel.HasBreakMessage);
        _time.Advance(TimeSpan.FromMinutes(41));
        await WaitUntilAsync(() => viewModel.BreakMessage.Contains("41 min"));

        await viewModel.TakeBreakCommand.ExecuteAsync();
        Assert.Equal("Descanso: quedan 05:00", viewModel.BreakMessage);
        Assert.True(viewModel.IsPaused);
        Assert.False(viewModel.CanTakeBreak);
        _time.Advance(TimeSpan.FromMinutes(5));
        await WaitUntilAsync(() => viewModel.BreakMessage.StartsWith("Se acabó", StringComparison.Ordinal));

        await viewModel.PauseCommand.ExecuteAsync();
        Assert.True(viewModel.IsRunning);
        Assert.False(viewModel.HasBreakMessage);
        viewModel.Suspend();
    }

    [Fact]
    public async Task FreeDuration_Chosen_CountsDownAndThenShowsExtraTime()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        Assert.True(viewModel.ShowFreeModeInfo);
        _dialogs.ChooseResults.Enqueue("Otra");
        _dialogs.PromptResults.Enqueue("45");
        await viewModel.EditFreeDurationCommand.ExecuteAsync();
        Assert.Equal(("45:00", "Duración: 45 min", 45), (viewModel.Elapsed, viewModel.FreeDurationSummary, _settings.FreeMinutes));
        Assert.False(viewModel.ShowFreeModeInfo);

        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromMinutes(41));
        await WaitUntilAsync(() => viewModel.Elapsed == "04:00");
        Assert.False(viewModel.HasBreakMessage);
        _time.Advance(new TimeSpan(0, 6, 15));
        await WaitUntilAsync(() => viewModel.Elapsed == "+02:15");

        Assert.Equal(("Tiempo cumplido", "Tiempo extra"), (viewModel.StatusLabel, viewModel.StopwatchDescription));
        Assert.True(viewModel.IsRunning);
        Assert.True(viewModel.CanTakeBreak);
        Assert.Single(_announcer.Messages);
        viewModel.Suspend();
    }

    [Fact]
    public async Task PlannedMinutes_PomodoroRemembered_OpensFreeWithoutSavingAndChosenDurationWins()
    {
        _settings.SaveMode(SessionMode.Pomodoro);
        _settings.SaveFreeMinutes(90);
        var viewModel = CreateFor(_database.Db, _session);
        viewModel.ApplyQueryAttributes(new Dictionary<string, object>
        {
            [SessionViewModel.GoalParameter] = _goal, [SessionViewModel.MinutesParameter] = 35
        });
        await viewModel.InitializeAsync();
        viewModel.Suspend();
        await viewModel.InitializeAsync();

        Assert.Equal((SessionMode.Libre, 35, false), (_session.Mode, _session.FreeMinutes, _session.HasStarted));
        Assert.Equal((SessionMode.Pomodoro, 90), (_settings.Mode, _settings.FreeMinutes));

        _dialogs.ChooseResults.Enqueue("25 min");
        await viewModel.EditFreeDurationCommand.ExecuteAsync();
        viewModel.Suspend();
        await viewModel.InitializeAsync();
        Assert.Equal((SessionMode.Libre, 25), (_session.Mode, _session.FreeMinutes));

        await viewModel.StartCommand.ExecuteAsync();
        await viewModel.FinishCommand.ExecuteAsync();
        Assert.Equal(SessionMode.Pomodoro, _session.Mode);
        viewModel.Suspend();
    }

    // ===================== Modo Pomodoro =====================

    [Fact]
    public async Task InitializeAsync_SavedPomodoroMode_AppliesModeAndPlanToSession()
    {
        var viewModel = await CreatePomodoroAsync(_goal, 50, 10);
        viewModel.Suspend();

        Assert.Equal(SessionMode.Pomodoro, _session.Mode);
        Assert.Equal(new PomodoroPlan(50, 10), _session.Pomodoro);
        Assert.True(viewModel.IsPomodoro);
        Assert.True(viewModel.ShowPlanEditor);
        Assert.False(viewModel.ShowPomodoroProgress);
        Assert.Equal("50 min de estudio · 10 min de descanso", viewModel.PlanSummary);
        Assert.Equal("50:00", viewModel.Elapsed);
        Assert.Equal("Sin empezar", viewModel.StatusLabel);
        Assert.Equal("Tiempo restante del bloque", viewModel.StopwatchDescription);
    }

    [Fact]
    public async Task SelectModeCommands_SessionStarted_CannotExecuteAndKeepMode()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();

        var canSelect = viewModel.SelectPomodoroModeCommand.CanExecute(null);
        viewModel.SelectPomodoroModeCommand.Execute(null);
        viewModel.Suspend();

        Assert.False(canSelect);
        Assert.False(viewModel.CanChangeMode);
        Assert.False(viewModel.EditPomodoroPlanCommand.CanExecute(null));
        Assert.Equal(SessionMode.Libre, _session.Mode);
        Assert.Equal(SessionMode.Libre, _settings.Mode);
    }

    [Fact]
    public async Task EditPomodoroPlanCommand_ValidValues_SavesAndAppliesPlan()
    {
        var viewModel = await CreatePomodoroAsync(_goal);
        _dialogs.PromptResults.Enqueue("45");
        _dialogs.PromptResults.Enqueue(" 15 ");

        await viewModel.EditPomodoroPlanCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Equal(new PomodoroPlan(45, 15), _settings.Plan);
        Assert.Equal(new PomodoroPlan(45, 15), _session.Pomodoro);
        Assert.Equal("45 min de estudio · 15 min de descanso", viewModel.PlanSummary);
        Assert.Equal("45:00", viewModel.Elapsed);
        Assert.Empty(_dialogs.Alerts);
    }

    [Theory]
    [InlineData("0", "5", "El bloque de estudio debe durar entre 1 y 180 minutos.")]
    [InlineData("181", "5", "El bloque de estudio debe durar entre 1 y 180 minutos.")]
    [InlineData("veinte", "5", "El bloque de estudio debe durar entre 1 y 180 minutos.")]
    [InlineData("30", "61", "El descanso debe durar entre 1 y 60 minutos.")]
    public async Task EditPomodoroPlanCommand_InvalidValue_ShowsAlertWithRangeAndKeepsPlan(string study, string rest, string expected)
    {
        var viewModel = await CreatePomodoroAsync(_goal);
        _dialogs.PromptResults.Enqueue(study);
        _dialogs.PromptResults.Enqueue(rest);

        await viewModel.EditPomodoroPlanCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Equal(("Revisa los datos", expected), Assert.Single(_dialogs.Alerts));
        Assert.Equal(PomodoroPlan.Default, _settings.Plan);
        Assert.Equal(PomodoroPlan.Default, _session.Pomodoro);
    }

    [Fact]
    public async Task ClockTick_PomodoroSessionAdvances_ShowsCountdownPhaseAndCompletedBlocks()
    {
        var viewModel = await CreatePomodoroAsync(_goal);
        await viewModel.StartCommand.ExecuteAsync();
        var atStart = (viewModel.Elapsed, viewModel.StatusLabel, viewModel.BlockLabel, viewModel.CompletedBlocksLabel);

        _time.Advance(TimeSpan.FromMinutes(26));
        await WaitUntilAsync(() => viewModel.BlockLabel == "Bloque 1 · Descanso");
        var onBreak = (viewModel.Elapsed, viewModel.StatusLabel, viewModel.CompletedBlocksLabel);
        _time.Advance(TimeSpan.FromMinutes(34));
        await WaitUntilAsync(() => viewModel.BlockLabel == "Bloque 3 · Estudio");
        var thirdBlock = (viewModel.Elapsed, viewModel.StatusLabel, viewModel.CompletedBlocksLabel);
        await viewModel.PauseCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Equal(("25:00", "Estudio", "Bloque 1 · Estudio", "0 bloques completados"), atStart);
        Assert.Equal(("04:00", "Descanso", "1 bloque completado"), onBreak);
        Assert.Equal(("25:00", "Estudio", "2 bloques completados"), thirdBlock);
        Assert.True(viewModel.ShowPomodoroProgress);
        Assert.False(viewModel.ShowPlanEditor);
        Assert.Equal("En pausa", viewModel.StatusLabel);
    }

    [Fact]
    public async Task ClockTick_PhaseChanges_VibratesOnce()
    {
        var viewModel = await CreatePomodoroAsync(_goal);
        await viewModel.StartCommand.ExecuteAsync();

        _time.Advance(TimeSpan.FromMinutes(25));
        await WaitUntilAsync(() => viewModel.Elapsed == "05:00");
        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => viewModel.Elapsed == "04:59");
        viewModel.Suspend();

        Assert.Equal([HapticKind.Click, HapticKind.LongPress], _haptics.Performed);
    }

    // ===================== Sesión =====================

    [Fact]
    public async Task InitializeAsync_WithGoalParameter_SelectsGoalAndLoadsHistory()
    {
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = _goal.Id, DurationSeconds = 60 });
        var viewModel = Create(_goal);

        await viewModel.InitializeAsync();

        Assert.Equal("LINQ", viewModel.GoalTitle);
        Assert.Single(viewModel.History);
        Assert.True(viewModel.StartCommand.CanExecute(null));
        Assert.False(viewModel.FinishCommand.CanExecute(null));
    }

    [Fact]
    public async Task InitializeAsync_OtherSessionRunning_SetsErrorAndKeepsCurrentGoal()
    {
        _session.SelectGoal(_goal);
        await _session.StartAsync();
        var viewModel = Create(new StudyGoal { Title = "Records" });

        await viewModel.InitializeAsync();
        viewModel.Suspend();

        Assert.True(viewModel.HasError);
        Assert.Equal("LINQ", viewModel.GoalTitle);
    }

    [Fact]
    public async Task InitializeAsync_OverlappingRestores_StartDisabledUntilLastRestoreEnds()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        // Con el catálogo ya incorporado, la sesión guardada desbloquea un logro nuevo que hay que celebrar.
        await achievements.EvaluateAsync();
        await _database.Db.SaveSessionAsync(new StudySession
        {
            GoalId = _goal.Id, StartedAtUtc = new DateTime(2026, 10, 14, 9, 0, 0, DateTimeKind.Utc), DurationSeconds = 60
        });

        // La restauración (compartida por las dos cargas) se queda pausada al quitar los avisos, dentro de RestoreAsync.
        var alerts = new FakePomodoroAlertPlatform { CancelGate = new TaskCompletionSource() };
        var session = new StudySessionService(_database.Db, _time, alerts, NullLogger<StudySessionService>.Instance, achievements);
        // Objetivo ya elegido en el servicio (sin parámetro de navegación, para no compartir _requestedGoal entre
        // las dos cargas): CanStart es true, así Iniciar depende solo del contador de restauraciones.
        session.SelectGoal(_goal);
        var viewModel = new SessionViewModel(_database.Db, session, _settings, alerts, _dialogs, _haptics, _time,
            NullLogger<SessionViewModel>.Instance, achievements, _navigation, _announcer, new CelebrationInbox(achievements), _shortcuts, new StudyStatsService(_database.Db, _time));

        // Cambios de Iniciar y de HasCelebration, en el orden en que ocurren.
        var events = new List<(string Name, bool Value)>();
        viewModel.StartCommand.CanExecuteChanged += (_, _) => events.Add(("start", viewModel.StartCommand.CanExecute(null)));
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionViewModel.HasCelebration)) events.Add(("celebration", viewModel.HasCelebration));
        };

        var first = viewModel.InitializeAsync();
        var second = viewModel.InitializeAsync();
        await alerts.CancelStarted.Task;
        Assert.False(viewModel.StartCommand.CanExecute(null));
        var beforeRelease = events.Count;
        Assert.DoesNotContain(events, e => e.Name == "celebration" && e.Value);

        alerts.CancelGate.SetResult();
        await Task.WhenAll(first, second);

        var afterRelease = events.Skip(beforeRelease).ToList();
        // El primer evento tras soltar la puerta es el fin de la primera carga, con la segunda aún restaurando:
        // Iniciar debe seguir deshabilitado (con un booleano se habilitaría aquí). Tras la última, habilitado.
        var starts = afterRelease.Where(e => e.Name == "start").Select(e => e.Value).ToList();
        Assert.NotEmpty(starts);
        Assert.False(starts[0]);
        Assert.True(starts[^1]);
        Assert.True(viewModel.StartCommand.CanExecute(null));

        // HasCelebration no parpadea: una vez visible se queda visible hasta el final.
        var celebrations = afterRelease.Where(e => e.Name == "celebration").Select(e => e.Value).ToList();
        var firstVisible = celebrations.IndexOf(true);
        Assert.True(firstVisible >= 0);
        Assert.All(celebrations.Skip(firstVisible), v => Assert.True(v));
        Assert.True(viewModel.HasCelebration);
    }

    [Fact]
    public async Task InitializeAsync_AppRestartedWithSessionInProgress_RestoresTimerAndNote()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var first = Create(_goal);
        await first.InitializeAsync();
        await first.StartCommand.ExecuteAsync();
        first.Note = "apuntes";
        first.Suspend();
        _time.Advance(TimeSpan.FromMinutes(25));
        await _session.WhenNoteSavedAsync();

        // El sistema cierra la app: servicio y ViewModel nuevos sobre la misma BD.
        var restartedSession = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        var restarted = CreateFor(_database.Db, restartedSession);
        await restarted.InitializeAsync();
        restarted.Suspend();

        Assert.Equal("LINQ", restarted.GoalTitle);
        Assert.True(restarted.HasStarted);
        Assert.True(restarted.IsRunning);
        Assert.Equal("apuntes", restarted.Note);
        Assert.Equal("00:25:00", restarted.Elapsed);
        Assert.True(restarted.FinishCommand.CanExecute(null));
    }

    [Fact]
    public async Task FinishCommand_RunningSession_InsertsSessionInHistory()
    {
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(75));

        await viewModel.FinishCommand.ExecuteAsync();

        Assert.Equal(75, Assert.Single(viewModel.History).DurationSeconds);
        Assert.False(viewModel.HasStarted);
        Assert.Empty(_dialogs.Alerts);
    }

    [Fact]
    public async Task FinishCommand_SaveFails_ShowsAlertAndKeepsSession()
    {
        var brokenSession = new StudySessionService(TestDatabase.CreateBroken(), _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        brokenSession.SelectGoal(_goal);
        await Assert.ThrowsAnyAsync<Exception>(brokenSession.StartAsync);
        var viewModel = CreateFor(_database.Db, brokenSession);

        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Equal("No se pudo guardar", Assert.Single(_dialogs.Alerts).Title);
        Assert.True(viewModel.HasStarted);
    }

    [Fact]
    public async Task SessionChanged_SuspendedViewModel_IsNotUpdated()
    {
        var hidden = Create(_goal);
        await hidden.InitializeAsync();
        hidden.Suspend();
        var notified = 0;
        hidden.PropertyChanged += (_, _) => notified++;

        _session.SelectGoal(new StudyGoal { Title = "Records" });

        Assert.Equal(0, notified);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > timeout) throw new TimeoutException("La condición no se cumplió a tiempo.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task PauseCommand_RunningSession_ShowsPausedStatusAndCountsElapsed()
    {
        var goal = new StudyGoal { Title = "LINQ", EstimatedMinutes = 60 };
        await _database.Db.SaveGoalAsync(goal);
        var viewModel = Create(goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        Assert.Equal("En curso", viewModel.StatusLabel);
        _time.Advance(TimeSpan.FromMinutes(30));

        await viewModel.PauseCommand.ExecuteAsync();

        Assert.True(viewModel.IsPaused);
        Assert.Equal("En pausa", viewModel.StatusLabel);
        Assert.Equal("30 de 60 min", viewModel.GoalMinutes);
        Assert.Equal(0.5, viewModel.GoalProgress, 3);
        viewModel.Suspend();
    }

    [Fact]
    public async Task SpaceShortcut_PageVisibleThenHidden_TogglesPauseOnlyWhileVisible()
    {
        var goal = new StudyGoal { Title = "LINQ", EstimatedMinutes = 60 };
        await _database.Db.SaveGoalAsync(goal);
        var viewModel = Create(goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();

        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.TogglePause));
        Assert.True(viewModel.IsPaused);
        // El comando sigue guardando la pausa en segundo plano: se espera antes de ocultar la página.
        for (var i = 0; i < 200 && viewModel.PauseCommand.IsExecuting; i++) await Task.Delay(5);
        viewModel.Suspend();

        Assert.False(_shortcuts.Dispatch(KeyboardShortcut.TogglePause));
        Assert.True(viewModel.IsPaused);
    }

    [Fact]
    public async Task PauseAndResumeShortcuts_Repeated_NeverToggle()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        Assert.True(_shortcuts.Dispatch(KeyboardShortcut.Resume));
        Assert.False(viewModel.HasStarted);
        await viewModel.StartCommand.ExecuteAsync();
        viewModel.ToggleFocusCommand.Execute(null);

        // Seguidos, sin esperar a que se guarde la pausa.
        foreach (var (shortcut, running) in new[]
                 {
                     (KeyboardShortcut.Resume, true), (KeyboardShortcut.Pause, false), (KeyboardShortcut.Pause, false),
                     (KeyboardShortcut.Resume, true), (KeyboardShortcut.Resume, true)
                 })
        {
            Assert.True(_shortcuts.Dispatch(shortcut));
            Assert.Equal(running, viewModel.IsRunning);
        }
        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();
    }

    [Fact]
    public async Task HistoryItems_Mobile_ShowsRowsOnlyWhenExpandedAndAlwaysInSplitView()
    {
        var now = _time.GetUtcNow().UtcDateTime;
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = _goal.Id, StartedAtUtc = now.AddDays(-1), DurationSeconds = 1500 });
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = _goal.Id, StartedAtUtc = now, DurationSeconds = 3300 });
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        viewModel.Suspend();

        // Móvil: el historial se resume en una fila plegada.
        Assert.Empty(viewModel.HistoryItems);
        Assert.Equal("2 sesiones · 1 h 20 min", viewModel.HistorySummary);
        viewModel.ToggleHistoryCommand.Execute(null);
        Assert.Equal(2, viewModel.HistoryItems.Count);

        // Escritorio: siempre a la vista, sin plegar.
        viewModel.ToggleHistoryCommand.Execute(null);
        viewModel.SetWindowWidth(1280);
        Assert.Equal(2, viewModel.HistoryItems.Count);
        Assert.False(viewModel.ShowHistoryToggle);
    }

    // ===================== Resumen al terminar =====================

    [Fact]
    public async Task FinishCommand_FirstSessionTodayWithWeeklyGoal_ShowsSummaryFromBeforeToAfter()
    {
        await _database.Db.SaveGoalAsync(_goal);
        await new StudyStatsService(_database.Db, _time).SaveWeeklyGoalAsync(null, 60);
        // Ayer (martes, esta semana), 30 min: la racha era de 1 día y la meta de 60 min iba por la mitad.
        await _database.Db.SaveSessionAsync(new StudySession
        {
            GoalId = _goal.Id, StartedAtUtc = new DateTime(2026, 10, 13, 9, 0, 0, DateTimeKind.Utc), DurationSeconds = 1800
        });
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromMinutes(15));

        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Empty(_dialogs.Alerts);
        Assert.True(viewModel.IsSummaryVisible);
        Assert.False(viewModel.ShowTimer);
        Assert.Equal("15 min", viewModel.SummaryMinutes);
        Assert.True(viewModel.AnimateSummary);
        Assert.Equal(0.75, viewModel.SummaryWeekProgress, 3);
        Assert.Equal("45 / 60 min", viewModel.SummaryWeekGoalLabel);
        Assert.True(viewModel.SummaryStreakIncreased);
        Assert.Equal(2, viewModel.SummaryStreakDays);
    }

    [Fact]
    public async Task FinishCommand_StatsFail_SavesAndShowsOnlyMinutesWithoutDialog()
    {
        await _database.Db.SaveGoalAsync(_goal);
        // Estadísticas sobre una BD que no se puede abrir (la ruta es una carpeta).
        var brokenStats = new StudyStatsService(new DBManager(Path.GetTempPath()), _time);
        var viewModel = CreateFor(_database.Db, _session, brokenStats);
        viewModel.ApplyQueryAttributes(new Dictionary<string, object> { [SessionViewModel.GoalParameter] = _goal });
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromMinutes(5));

        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Empty(_dialogs.Alerts);
        Assert.Single(await _database.Db.GetSessionsForGoalAsync(_goal.Id));
        Assert.True(viewModel.IsSummaryVisible);
        Assert.Equal("5 min", viewModel.SummaryMinutes);
        Assert.False(viewModel.SummaryHasWeeklyGoal);
        Assert.False(viewModel.SummaryShowWeekTotal);
        Assert.False(viewModel.SummaryHasStreak);
    }

    [Fact]
    public async Task AnotherSessionCommand_AfterSummary_StartsSameGoalAndHidesSummary()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await viewModel.FinishCommand.ExecuteAsync();

        await viewModel.AnotherSessionCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.False(viewModel.IsSummaryVisible);
        Assert.True(viewModel.HasStarted);
        Assert.Equal(_goal.Id, _session.Goal?.Id);
    }

    [Fact]
    public async Task SelectGoal_OtherGoalWhileSummaryVisible_ClosesSummary()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var viewModel = Create(_goal);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        await viewModel.FinishCommand.ExecuteAsync();

        // Otra pantalla de Sesión (otra pestaña) elige otro objetivo: el resumen no debe mezclar los dos.
        var other = new StudyGoal { Title = "SQL" };
        await _database.Db.AddSessionTaskAsync(new SessionTask { GoalId = other.Id, Title = "JOIN" });
        _session.SelectGoal(other);
        viewModel.Suspend();

        Assert.False(viewModel.IsSummaryVisible);
        Assert.False(viewModel.AnotherSessionCommand.CanExecute(null));
        // El cambio carga el historial y las tareas sin que nadie lo espere: si la base de datos se cierra antes, SQLite tumba el proceso.
        await WaitUntilAsync(() => !viewModel.IsBusy && viewModel.Tasks.Items.Count > 0);
    }

    // ===================== Banner de logros =====================
}
