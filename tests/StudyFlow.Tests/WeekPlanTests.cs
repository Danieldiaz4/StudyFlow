using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Lo planificado en Hoy (Windows): bloques, siguiente paso, días pasados, calendario del mes y esquema v13.</summary>
public sealed class WeekPlanTests : IAsyncDisposable
{
    // Domingo: el lunes siguiente ya es otra semana.
    private static readonly DateTime Sunday = new(2027, 1, 3);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(Sunday.AddHours(10), TimeSpan.Zero));
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly StudyTopic _topic = new() { Name = "Álgebra" };
    private readonly StudySessionService _session;
    private readonly WeekPlanService _service;

    public WeekPlanTests()
    {
        _session = new(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        _service = new(_database.Db, _time, isSupported: true);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private MainViewModel CreateToday(bool isSupported = true, WeekPlanSettingsService? settings = null)
    {
        var achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        return new(_session, new StudyStatsService(_database.Db, _time), _database.Db, _navigation, _time, NullLogger<MainViewModel>.Instance,
            achievements, new FakeAccessibilityAnnouncer(), new CelebrationInbox(achievements), new KeyboardShortcutDispatcher(), new FakeHapticService(),
            weekPlan: new WeekPlanService(_database.Db, _time, isSupported), dialogs: _dialogs, weekPlanSettings: settings);
    }

    private async Task<StudyGoal> AddGoalAsync(string title, GoalPriority priority = GoalPriority.Media)
    {
        var goal = new StudyGoal { Title = title, TopicId = _topic.Id, Priority = priority };
        await _database.Db.SaveGoalAsync(goal, _topic);
        return goal;
    }

    private async Task PlanAsync(StudyGoal goal, DateTime day, int minutes)
    {
        await _database.Db.AddStudyBlockAsync(new StudyBlock { GoalId = goal.Id, Date = day, Minutes = minutes, CreatedAtUtc = _time.GetUtcNow().UtcDateTime });
        _time.Advance(TimeSpan.FromSeconds(1));
    }

    private Task StudyAsync(StudyGoal goal, DateTime day, int minutes) => _database.Db.SaveSessionAsync(
        new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.SpecifyKind(day.AddHours(9), DateTimeKind.Utc), DurationSeconds = minutes * 60 });

    [Fact]
    public async Task LoadAsync_TwoBlocksOfTheSameGoal_FillInOrderAndMovingKeepsWhatWasStudied()
    {
        var goal = await AddGoalAsync("Matrices");
        await PlanAsync(goal, Sunday, 50);
        await PlanAsync(goal, Sunday, 25);
        await StudyAsync(goal, Sunday, 60);

        var blocks = (await _service.LoadAsync()).Blocks;
        Assert.Equal([(true, 0), (false, 15)], blocks.Select(b => (b.IsDone, b.RemainingMinutes)));

        // Al día siguiente solo pasa lo que falta y va detrás de lo que ya tenía: los 10 minutos estudiados siguen contando el domingo.
        await PlanAsync(goal, Sunday.AddDays(1), 30);
        await _service.MoveAsync([blocks[1]], Sunday.AddDays(1));
        Assert.Equal([(Sunday, 50, true), (Sunday, 10, true), (Sunday.AddDays(1), 30, false), (Sunday.AddDays(1), 15, false)],
            (await _service.LoadAsync()).Blocks.Select(b => (b.Block.Date, b.Block.Minutes, b.IsDone)));
    }

    [Fact]
    public async Task NextStep_SessionThenTodayBlockThenSuggestion_ShowsTaskAndStudiesTheMissingMinutes()
    {
        var planned = await AddGoalAsync("Matrices", GoalPriority.Baja);
        await AddGoalAsync("Vectores", GoalPriority.Alta);
        var completed = new StudyGoal { Title = "Límites", TopicId = _topic.Id, Status = GoalStatus.Completado };
        await _database.Db.SaveGoalAsync(completed);
        await PlanAsync(completed, Sunday, 25);
        await PlanAsync(planned, Sunday, 50);
        await StudyAsync(planned, Sunday, 20);
        await _database.Db.AddSessionTaskAsync(new SessionTask { GoalId = planned.Id, Title = "Tema 3", IsDone = true });
        await _database.Db.AddSessionTaskAsync(new SessionTask { GoalId = planned.Id, Title = "Tema 4", CreatedAtUtc = _time.GetUtcNow().UtcDateTime });
        var today = CreateToday();
        var plan = today.WeekPlan!;

        await today.InitializeAsync();
        Assert.Equal(("Matrices", "Álgebra", 30, "Tarea: Tema 4"), (plan.NextStep!.Goal.Title, plan.NextStep.Topic, plan.NextStep.Minutes!.Value, plan.NextStep.Task));
        // El bloque sin hacer de un objetivo completado no se muestra.
        Assert.Equal("Matrices", Assert.Single(plan.Days[6].Blocks).Title);
        await plan.StudyNextStepCommand.ExecuteAsync();
        Assert.Equal(30, _navigation.Navigations[^1].Parameters![SessionViewModel.MinutesParameter]);
        today.Suspend();

        _session.SelectGoal(completed);
        completed.Status = GoalStatus.EnProgreso;
        await _session.StartAsync();
        await today.InitializeAsync();
        Assert.True(plan.NextStep!.IsSession);
        today.Suspend();

        await _session.FinishAsync();
        await StudyAsync(planned, Sunday, 30);
        await today.InitializeAsync();
        Assert.Equal(("Vectores", (int?)null), (plan.NextStep!.Goal.Title, plan.NextStep.Minutes));
        today.Suspend();
    }

    [Fact]
    public async Task PastBlocks_Undone_AreOfferedOnceAndMoveToToday()
    {
        var goal = await AddGoalAsync("Matrices");
        await PlanAsync(goal, Sunday.AddDays(-10), 25);
        await PlanAsync(goal, Sunday.AddDays(-1), 50);
        await StudyAsync(goal, Sunday.AddDays(-10), 25);
        var today = CreateToday();

        await today.InitializeAsync();
        Assert.Equal("Matrices, 50 min", today.WeekPlan!.PastDetail);
        today.Suspend();

        // Abrir otra vez la app sin haber decidido no vuelve a preguntar.
        var reopened = CreateToday();
        await reopened.InitializeAsync();
        Assert.False(reopened.WeekPlan!.HasPast);
        reopened.Suspend();

        await today.WeekPlan.MovePastCommand.ExecuteAsync();
        Assert.False(today.WeekPlan.HasPast);
        Assert.Equal(50, today.WeekPlan.NextStep!.Minutes);
    }

    [Fact]
    public async Task WeekChange_AppOpenOverMidnight_NextWeekBecomesCurrent()
    {
        var goal = await AddGoalAsync("Matrices");
        await AddGoalAsync("Vectores");
        var today = CreateToday();
        var plan = today.WeekPlan!;
        await today.InitializeAsync();
        Assert.Equal((6, Sunday.AddDays(-6)), (plan.TodayIndex, plan.Days[0].Date));
        Assert.Equal([6], plan.Days.Select((d, i) => (d, i)).Where(x => x.d.CanAdd).Select(x => x.i));

        // El domingo se planifica el lunes desde la semana siguiente.
        plan.ToggleWeekCommand.Execute(null);
        Assert.Equal((-1, Sunday.AddDays(1)), (plan.TodayIndex, plan.Days[0].Date));
        _dialogs.ChooseResults.Enqueue("Matrices · Álgebra");
        _dialogs.ChooseResults.Enqueue("50 min");
        await plan.AddCommand.ExecuteAsync(plan.Days[0]);
        Assert.Equal(goal.Id, Assert.Single(plan.Days[0].Blocks).Goal.Id);
        Assert.Null(plan.NextStep!.Minutes);

        _time.Advance(TimeSpan.FromHours(14));
        for (var i = 0; i < 100 && plan.NextStep?.Minutes is null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);

        Assert.Equal((50, 0, false), (plan.NextStep!.Minutes!.Value, plan.TodayIndex, plan.ShowsNextWeek));
        today.Suspend();
        Assert.Null(CreateToday(isSupported: false).WeekPlan);
    }

    [Fact]
    public async Task Month_ShowsWholeWeeksWithBlocksAndStudyAndPlansUntilTheEndOfNextMonth()
    {
        // Domingo 3 de enero: el mes empieza en viernes y su primera semana es de diciembre.
        var goal = await AddGoalAsync("Matrices");
        await PlanAsync(goal, new DateTime(2026, 12, 30), 25);
        await PlanAsync(goal, Sunday.AddDays(20), 50);
        await StudyAsync(goal, new DateTime(2026, 12, 30), 30);
        var today = CreateToday();
        await today.InitializeAsync();
        today.Suspend();
        var month = today.WeekPlan!.Month;

        Assert.Equal((35, new DateTime(2026, 12, 28), Sunday, "Enero de 2027"), (month.Days.Count, month.Days[0].Date, month.SelectedDate, month.Title));
        Assert.Equal((true, 30 * 60, false), (month.Days[2].Blocks[0].IsDone, month.Days[2].StudiedSeconds, month.Days[2].CanAdd));

        // Añadir desde el detalle usa las mismas reglas y refresca el mes sin perder el día elegido.
        month.SelectCommand.Execute(Sunday.AddDays(20));
        _dialogs.ChooseResults.Enqueue("25 min");
        await today.WeekPlan.AddCommand.ExecuteAsync(month.SelectedDay);
        Assert.Equal((Sunday.AddDays(20), 2), (month.SelectedDate, month.SelectedDay!.Blocks.Count));

        // Febrero es el último: su último día se puede planificar y el siguiente no.
        await month.GoToAsync(new DateTime(2027, 2, 1));
        Assert.False(month.CanGoNext);
        Assert.Equal(new DateTime(2027, 2, 28), month.Days.Last(d => d.CanAdd).Date);
        Assert.Equal((new DateTime(2027, 2, 1), true), (month.SelectedDate, month.ShowGoToToday));
    }

    [Fact]
    public async Task MonthOrWeek_Chosen_IsRememberedAndFollowsTodayIntoANewMonth()
    {
        await AddGoalAsync("Matrices");
        var settings = new WeekPlanSettingsService(new FakePreferences());
        var today = CreateToday(settings: settings);
        await today.InitializeAsync();
        today.Suspend();
        Assert.True(today.WeekPlan!.ShowsMonth);
        today.WeekPlan.ShowWeekCommand.Execute(null);

        var reopened = CreateToday(settings: settings);
        await reopened.InitializeAsync();
        reopened.Suspend();
        Assert.True(reopened.WeekPlan!.ShowsWeek);
        // Sin verse, el mes no se lee.
        Assert.Empty(reopened.WeekPlan.Month.Days);

        _time.Advance(TimeSpan.FromDays(30));
        await today.WeekPlan.Month.LoadAsync();
        Assert.Equal((new DateTime(2027, 2, 1), new DateTime(2027, 2, 2)), (today.WeekPlan.Month.Month, today.WeekPlan.Month.SelectedDate));
    }

    [Fact]
    public async Task MigrationFromV12_AndRestoringItsBackup_KeepDataAndAcceptBlocks()
    {
        var goal = await AddGoalAsync("Matrices");
        var db = _database.Db;
        _database.ExecuteRaw("DROP TABLE StudyBlocks");
        _database.ExecuteRaw("PRAGMA user_version = 12");
        var oldBackup = _database.FilePath + ".v12";
        File.Copy(_database.FilePath, oldBackup);
        var migrated = new DBManager(_database.FilePath);
        Assert.Equal(DBManager.SchemaVersion, await migrated.GetSchemaVersionAsync());
        await PlanAsync(goal, Sunday, 50);
        var backup = _database.FilePath + ".v13";
        await db.BackupToAsync(backup);

        await db.RestoreFromAsync(oldBackup);
        Assert.Empty((await _service.LoadAsync()).Blocks);
        Assert.NotNull(await db.GetGoalAsync(goal.Id));
        await db.RestoreFromAsync(backup);
        Assert.Equal(50, Assert.Single((await _service.LoadAsync()).Blocks).Block.Minutes);

        await db.DeleteGoalAsync(goal);
        Assert.Empty((await _service.LoadAsync()).Blocks);
    }

    [Theory]
    [InlineData(934, 1, true)]      // Ventana de 1280 con el menú lateral.
    [InlineData(662, 1, false)]     // Ventana de 1008: lista.
    [InlineData(934, 1.5, false)]   // Texto del sistema ampliado: lista.
    public void FitsColumns_WidthAndTextScale_UsesColumnsOnlyWhenReadable(double width, double scale, bool expected) =>
        Assert.Equal(expected, WeekDaysLayout.FitsColumns(width, scale));

    [Fact]
    public void AssignColors_UpToSixTopics_NeverRepeatsAColor()
    {
        // Sin repartir, seis Id al azar casi siempre repiten alguno.
        for (var run = 0; run < 20; run++)
        {
            var ids = Enumerable.Range(0, 6).Select(i => $"tema-{run}-{i}").ToList();
            Assert.Equal([1, 2, 3, 4, 5, 6], WeekPlanModel.AssignColors(ids).Values.Order());
        }
        Assert.All(WeekPlanModel.AssignColors(Enumerable.Range(0, 9).Select(i => $"tema-{i}")).Values, color => Assert.InRange(color, 1, 6));
    }
}
