using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class StudyPlanViewModelTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeHapticService _haptics = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly StudySessionService _session;
    private readonly StudyPlanViewModel _viewModel;

    public StudyPlanViewModelTests()
    {
        _session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        _viewModel = Create(_database.Db);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudyPlanViewModel Create(DBManager db) =>
        new(db, _session, new StudyStatsService(db, _time), _dialogs, _navigation, _haptics, NullLogger<StudyPlanViewModel>.Instance, new KeyboardShortcutDispatcher());

    private async Task<StudyGoal> AddGoalAsync(string topic, string title, string minutes = "30")
    {
        _viewModel.TopicName = topic;
        _viewModel.GoalTitle = title;
        _viewModel.EstimatedMinutes = minutes;
        await _viewModel.AddCommand.ExecuteAsync();
        return _viewModel.Topics.SelectMany(g => g).Single(g => g.Title == title);
    }

    [Fact]
    public async Task PlanBlockCommand_WindowsAndActiveGoal_AddsBlockOnTheChosenDay()
    {
        var goal = await AddGoalAsync("SQL", "Índices");
        await _viewModel.PlanBlockCommand.ExecuteAsync(goal);
        Assert.Empty(_dialogs.Choices);

        var plan = new WeekPlanService(_database.Db, _time, isSupported: true);
        var viewModel = new StudyPlanViewModel(_database.Db, _session, new StudyStatsService(_database.Db, _time), _dialogs, _navigation, _haptics,
            NullLogger<StudyPlanViewModel>.Instance, new KeyboardShortcutDispatcher(), weekPlan: plan);
        // La lista corta acaba el domingo de la semana que viene; lo demás se elige por semanas.
        _dialogs.ChooseResults.Enqueue("Más adelante");
        _dialogs.ChooseResults.Enqueue(DBManager.WeekStartOf(plan.LastDay) is var monday && monday == plan.LastDay
            ? StudyBlockPrompt.LongDay(monday) : ProgressViewModel.FormatWeekRange(monday, plan.LastDay));
        _dialogs.ChooseResults.Enqueue(StudyBlockPrompt.LongDay(plan.LastDay));
        _dialogs.ChooseResults.Enqueue("25 min");
        await viewModel.PlanBlockCommand.ExecuteAsync(goal);

        var block = Assert.Single((await plan.LoadMonthAsync(plan.LastDay)).Blocks).Block;
        Assert.Equal((goal.Id, plan.LastDay, 25), (block.GoalId, block.Date, block.Minutes));
        Assert.All(_dialogs.Choices, choice => Assert.InRange(choice.Options.Length, 1, 15));
    }

    [Theory]
    [InlineData("", "objetivo")]
    [InlineData("tema", " ")]
    public async Task AddCommand_MissingFields_ShowsValidationAndSavesNothing(string topic, string title)
    {
        _viewModel.TopicName = topic;
        _viewModel.GoalTitle = title;

        await _viewModel.AddCommand.ExecuteAsync();

        Assert.Equal("Escribe un tema y un objetivo.", Assert.Single(_dialogs.Alerts).Message);
        Assert.Empty(await _database.Db.GetGoalsAsync());
    }

    [Fact]
    public async Task AddCommand_NewTopics_AddsGroupsSortedAndClearsForm()
    {
        await AddGoalAsync("SQL", "Índices", "45");
        await AddGoalAsync("C#", "async/await");

        Assert.Equal(["C#", "SQL"], _viewModel.Topics.Select(t => t.Name));
        Assert.Equal(45, _viewModel.Topics[1].Single().EstimatedMinutes);
        Assert.Equal(string.Empty, _viewModel.TopicName);
        Assert.Equal("30", _viewModel.EstimatedMinutes);
        Assert.Equal("2 objetivos · 2 temas", _viewModel.Summary);
        Assert.False(_viewModel.IsEmpty);
    }

    [Fact]
    public async Task AddCommand_ExistingTopicDifferentCase_ReusesGroup()
    {
        await AddGoalAsync("C#", "LINQ");
        await AddGoalAsync("c#", "Records");

        var group = Assert.Single(_viewModel.Topics);
        Assert.Equal(2, group.Count);
        Assert.Single(await _database.Db.GetTopicsAsync());
    }

    [Fact]
    public async Task InitializeAsync_SavedData_LoadsGroupsWithGoals()
    {
        await AddGoalAsync("C#", "LINQ");
        var reloaded = Create(_database.Db);

        await reloaded.InitializeAsync();

        Assert.Equal("LINQ", Assert.Single(Assert.Single(reloaded.Topics)).Title);
    }

    [Fact]
    public async Task EditCommand_ValidInput_UpdatesAndPersistsGoal()
    {
        var goal = await AddGoalAsync("C#", "LINQ");
        _dialogs.PromptResults.Enqueue("  LINQ avanzado ");
        _dialogs.PromptResults.Enqueue("50");

        await _viewModel.EditCommand.ExecuteAsync(goal);

        Assert.Equal("LINQ avanzado", goal.Title);
        Assert.Equal(50, goal.EstimatedMinutes);
        var stored = Assert.Single(await _database.Db.GetGoalsAsync());
        Assert.Equal("LINQ avanzado", stored.Title);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task EditCommand_InvalidMinutes_ShowsValidationAndSavesNothing(string minutes)
    {
        var goal = await AddGoalAsync("C#", "LINQ");
        _dialogs.Alerts.Clear();
        _dialogs.PromptResults.Enqueue("LINQ avanzado");
        _dialogs.PromptResults.Enqueue(minutes);

        await _viewModel.EditCommand.ExecuteAsync(goal);

        Assert.Equal("Revisa los datos", Assert.Single(_dialogs.Alerts).Title);
        Assert.Equal("LINQ", goal.Title);
        Assert.Equal(30, goal.EstimatedMinutes);
        Assert.Equal("LINQ", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
    }

    [Fact]
    public async Task EditCommand_GoalOfRestoredSession_SessionUsesEditedGoal()
    {
        var goal = await AddGoalAsync("C#", "LINQ");
        _session.SelectGoal(await RestoredCopyAsync(goal));
        _dialogs.PromptResults.Enqueue("LINQ avanzado");
        _dialogs.PromptResults.Enqueue("50");

        await _viewModel.EditCommand.ExecuteAsync(goal);

        Assert.Same(goal, _session.Goal);
        Assert.Equal("LINQ avanzado", _session.Goal?.Title);
        Assert.Equal(50, _session.Goal?.EstimatedMinutes);
    }

    /// <summary>Sesión recuperada al abrir la app: su objetivo es otra instancia leída de la BD.</summary>
    private async Task<StudyGoal> RestoredCopyAsync(StudyGoal goal)
    {
        var restored = await _database.Db.GetGoalAsync(goal.Id);
        Assert.NotNull(restored);
        Assert.NotSame(goal, restored);
        return restored;
    }

    [Fact]
    public async Task CompleteCommand_Goal_MarksCompletedAndPersists()
    {
        var goal = await AddGoalAsync("C#", "LINQ");

        await _viewModel.CompleteCommand.ExecuteAsync(goal);

        Assert.Equal(GoalStatus.Completado, goal.Status);
        Assert.Equal(0, await _database.Db.CountPendingGoalsAsync());
    }

    [Fact]
    public async Task StartSessionCommand_OtherSessionRunning_ShowsAlertAndDoesNotNavigate()
    {
        var running = await AddGoalAsync("C#", "LINQ");
        var other = await AddGoalAsync("C#", "Records");
        _dialogs.Alerts.Clear();
        _session.SelectGoal(running);
        await _session.StartAsync();

        await _viewModel.StartSessionCommand.ExecuteAsync(other);

        Assert.Equal("Sesión en curso", Assert.Single(_dialogs.Alerts).Title);
        Assert.Empty(_navigation.Navigations);
    }

    [Fact]
    public async Task ArchiveCommand_Confirmed_ArchivesAndHidesActions()
    {
        var goal = await AddGoalAsync("C#", "LINQ");

        await _viewModel.ArchiveCommand.ExecuteAsync(goal);

        Assert.Equal(GoalStatus.Archivado, goal.Status);
        Assert.False(goal.IsActive);
        Assert.False(goal.IsNotArchived);
    }

    [Fact]
    public async Task UnarchiveCommand_ArchivedGoalWithSessions_ReturnsToInProgress()
    {
        var goal = await AddGoalAsync("C#", "LINQ");
        await _viewModel.ArchiveCommand.ExecuteAsync(goal);
        goal.StudiedSeconds = 600;

        await _viewModel.UnarchiveCommand.ExecuteAsync(goal);

        Assert.Equal(GoalStatus.EnProgreso, goal.Status);
        Assert.Equal(GoalStatus.EnProgreso, (await _database.Db.GetGoalAsync(goal.Id))!.Status);
    }

    [Fact]
    public async Task InitializeAsync_StatusChangedElsewhere_RefreshesStatusSoEditDoesNotRevertIt()
    {
        await _viewModel.InitializeAsync();
        var goal = await AddGoalAsync("C#", "LINQ");
        // Otra pantalla (Inicio) empieza una sesión con su propia instancia del objetivo.
        var otherInstance = (await _database.Db.GetGoalAsync(goal.Id))!;
        _session.SelectGoal(otherInstance);
        await _session.StartAsync();

        await _viewModel.InitializeAsync();
        _dialogs.PromptResults.Enqueue("LINQ avanzado");
        _dialogs.PromptResults.Enqueue("30");
        await _viewModel.EditCommand.ExecuteAsync(goal);

        Assert.Equal(GoalStatus.EnProgreso, goal.Status);
        Assert.Equal(GoalStatus.EnProgreso, (await _database.Db.GetGoalAsync(goal.Id))!.Status);
        Assert.Same(goal, _session.Goal);
    }

    [Fact]
    public async Task EditGlobalWeeklyGoalCommand_ValidMinutes_SavesAndShowsLabel()
    {
        await _viewModel.InitializeAsync();
        _dialogs.PromptResults.Enqueue(" 300 ");

        await _viewModel.EditGlobalWeeklyGoalCommand.ExecuteAsync();

        Assert.Equal(300, _viewModel.GlobalWeeklyGoalMinutes);
        Assert.Equal("300 min por semana", _viewModel.GlobalWeeklyGoalLabel);
        var saved = Assert.Single(await _database.Db.GetWeeklyGoalsAsync());
        Assert.Null(saved.TopicId);
        Assert.Equal(300, saved.Minutes);
    }

    [Fact]
    public async Task EditTopicWeeklyGoalCommand_ValidMinutes_SavesForTopicAndLoadsAfterRestart()
    {
        await _viewModel.InitializeAsync();
        await AddGoalAsync("C#", "LINQ");
        var group = Assert.Single(_viewModel.Topics);
        _dialogs.PromptResults.Enqueue("90");

        await _viewModel.EditTopicWeeklyGoalCommand.ExecuteAsync(group);

        Assert.Equal("90 min/sem", group.WeeklyGoalLabel);
        var reopened = Create(_database.Db);
        await reopened.InitializeAsync();
        Assert.Equal(90, Assert.Single(reopened.Topics).WeeklyGoalMinutes);
        Assert.Null(reopened.GlobalWeeklyGoalMinutes);
    }

    [Fact]
    public async Task InitializeAsync_AfterBackupRestored_ReloadsTopicsAndGoals()
    {
        await AddGoalAsync("C#", "Actual");
        var backup = await CreateBackupAsync("SQL", "Copiado");

        await _database.Db.RestoreFromAsync(backup);
        File.Delete(backup);
        await _viewModel.InitializeAsync();

        var group = Assert.Single(_viewModel.Topics);
        Assert.Equal("SQL", group.Name);
        Assert.Equal("Copiado", Assert.Single(group).Title);
        Assert.Equal("1 objetivo · 1 tema", _viewModel.Summary);
    }

    [Fact]
    public async Task SelectFilterCommand_EachFilter_ShowsOnlyItsGoalsAndKeepsCounts()
    {
        await _viewModel.InitializeAsync();
        var done = await AddGoalAsync("C#", "LINQ");
        var pending = await AddGoalAsync("C#", "Records");
        await _viewModel.CompleteCommand.ExecuteAsync(done);

        // Activos (por defecto): el completado sale de la lista al momento.
        Assert.Equal([pending], _viewModel.VisibleTopics.SelectMany(g => g));
        Assert.Equal("Activos (1)", _viewModel.ActiveFilterLabel);
        Assert.Equal("Completados (1)", _viewModel.CompletedFilterLabel);
        Assert.Equal("Archivados (0)", _viewModel.ArchivedFilterLabel);

        _viewModel.SelectFilterCommand.Execute(GoalFilter.Completed);
        Assert.Equal([done], _viewModel.VisibleTopics.SelectMany(g => g));

        _viewModel.SelectFilterCommand.Execute(GoalFilter.Archived);
        Assert.Empty(_viewModel.VisibleTopics);
        Assert.True(_viewModel.ShowFilterEmptyState);
        Assert.Equal("2 objetivos · 1 tema", _viewModel.Summary);
    }

    [Fact]
    public async Task SelectGoalCommand_OnlyInSplitView_ShowsDetailFigures()
    {
        await _viewModel.InitializeAsync();
        var goal = await AddGoalAsync("C#", "LINQ", "60");
        var now = _time.GetUtcNow().UtcDateTime;
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = now.AddDays(-2), DurationSeconds = 600 });
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = now, DurationSeconds = 600 });

        // En móvil una tarjeta no abre nada.
        await _viewModel.SelectGoalCommand.ExecuteAsync(goal);
        Assert.Null(_viewModel.SelectedGoal);

        _viewModel.SetWindowWidth(1280);
        await _viewModel.InitializeAsync(); // vuelve a la pestaña: refresca el tiempo y el detalle

        Assert.Same(goal, _viewModel.SelectedGoal);
        Assert.True(goal.IsSelected);
        Assert.Equal("2", _viewModel.SelectedSessionCountLabel);
        Assert.Equal("40 min", _viewModel.SelectedRemainingLabel);
        Assert.Equal(_viewModel.SelectedGoalSessions[0].DateLabel, _viewModel.SelectedLastSessionLabel);
        Assert.Equal(now, _viewModel.SelectedGoalSessions[0].StartedAtUtc);

        _viewModel.SetWindowWidth(800);
        Assert.False(goal.IsSelected);
    }

    [Fact]
    public async Task MoreActionsCommand_ChooseComplete_CompletesGoalAndOffersOnlyValidActions()
    {
        var goal = await AddGoalAsync("C#", "LINQ");
        _dialogs.ChooseResults.Enqueue("Completar");

        await _viewModel.MoreActionsCommand.ExecuteAsync(goal);

        var choice = Assert.Single(_dialogs.Choices);
        Assert.Equal(["Editar", "Completar"], choice.Options);
        Assert.Equal("Archivar", choice.Destruction);
        Assert.Equal(GoalStatus.Completado, goal.Status);
        Assert.Equal(GoalStatus.Completado, (await _database.Db.GetGoalAsync(goal.Id))!.Status);
    }

    /// <summary>Copia de otra instalación con un tema y un objetivo.</summary>
    private static async Task<string> CreateBackupAsync(string topicName, string title)
    {
        var other = new TestDatabase();
        try
        {
            var topic = new StudyTopic { Name = topicName };
            await other.Db.SaveGoalAsync(new StudyGoal { TopicId = topic.Id, Title = title, EstimatedMinutes = 30 }, topic);
            var path = Path.Combine(Path.GetTempPath(), "StudyFlowTests", $"{Guid.NewGuid():N}.db3");
            await other.Db.BackupToAsync(path);
            return path;
        }
        finally { await other.DisposeAsync(); }
    }
}
