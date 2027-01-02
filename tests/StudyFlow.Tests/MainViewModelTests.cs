using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class MainViewModelTests : IAsyncDisposable
{
    private readonly FakeNavigationService _navigation = new();
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeHapticService _haptics = new();
    private readonly MainViewModel _viewModel;

    public MainViewModelTests() => _viewModel = Create(NewSession());

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private AchievementService? _achievements;
    private AchievementService Achievements => _achievements ??= new(_database.Db, _time, new AchievementEvaluator());

    private StudySessionService NewSession() =>
        new(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance, Achievements);

    private MainViewModel Create(StudySessionService session, IActiveRoomGate? roomGate = null, Lazy<IRoomsService>? rooms = null) =>
        new(session, new StudyStatsService(_database.Db, _time, Achievements), _database.Db,
            _navigation, _time, NullLogger<MainViewModel>.Instance, Achievements, _announcer, new CelebrationInbox(Achievements), new KeyboardShortcutDispatcher(),
            _haptics, roomGate: roomGate, rooms: rooms);

    [Fact]
    public async Task SessionDiscarded_WhileVisible_SuggestsItsGoalAgain()
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        var session = NewSession();
        session.SelectGoal(goal);
        await session.StartAsync();
        var viewModel = Create(session);
        await viewModel.InitializeAsync();
        Assert.False(viewModel.HasNextGoal);
        var suggested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, _) => { if (viewModel.HasNextGoal) suggested.TrySetResult(); };

        await session.DiscardAsync();

        await suggested.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        viewModel.Suspend();
    }

    [Fact]
    public async Task InitializeAsync_NewSessionAfterFirstLoad_AnimatesHeroOnlyInThatLoad()
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);

        // Valor de AnimateHeroChanges cada vez que la vista recibe la cifra del Hero.
        var animateOnHeroChange = new List<bool>();
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.TodayMinutesValue)) animateOnHeroChange.Add(_viewModel.AnimateHeroChanges);
        };

        // El primer arranque no celebra: el Hero aparece con sus valores, sin animar ni vibrar.
        await _viewModel.InitializeAsync();
        Assert.NotEmpty(animateOnHeroChange);
        Assert.All(animateOnHeroChange, Assert.False);
        Assert.Empty(_haptics.Performed);

        animateOnHeroChange.Clear();
        _viewModel.Suspend();
        var today = _time.GetUtcNow().UtcDateTime.Date;
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = today.AddHours(8), DurationSeconds = 25 * 60 });
        await _viewModel.InitializeAsync();

        Assert.NotEmpty(animateOnHeroChange);
        Assert.All(animateOnHeroChange, Assert.True);
        Assert.Equal(25, _viewModel.TodayMinutesValue);
        // Subir minutos o racha no vibra (la sesión ya vibró al guardarse); solo un logro nuevo.
        var vibrations = _haptics.Performed.Count;
        Assert.Equal(_viewModel.HasCelebration ? 1 : 0, vibrations);

        // La siguiente carga sin sesión nueva ya no celebra ni vuelve a vibrar por el mismo aviso.
        animateOnHeroChange.Clear();
        _viewModel.Suspend();
        await _viewModel.InitializeAsync();
        Assert.All(animateOnHeroChange, Assert.False);
        Assert.False(_viewModel.AnimateHeroChanges);
        Assert.Equal(vibrations, _haptics.Performed.Count);
    }

    [Fact]
    public async Task ContinueSessionCommand_AppRestartedWithSessionInProgress_OpensSessionWithItsGoal()
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        var before = NewSession();
        before.SelectGoal(goal);
        await before.StartAsync();
        var viewModel = Create(NewSession());

        await viewModel.InitializeAsync();
        await viewModel.ContinueSessionCommand.ExecuteAsync();

        Assert.True(viewModel.HasActiveSession);
        Assert.Equal("LINQ", viewModel.ActiveSessionTitle);
        Assert.Equal("Sesión en curso", viewModel.ActiveSessionStatus);
        var (route, parameters) = Assert.Single(_navigation.Navigations);
        Assert.Equal(StudyPlanViewModel.SessionRoute, route);
        Assert.Equal(goal.Id, ((StudyGoal)parameters![SessionViewModel.GoalParameter]).Id);
    }

    [Fact]
    public async Task InitializeAsync_GoalsAndSessions_ShowsTodayStreakAndNextGoal()
    {
        var topic = new StudyTopic { Name = "C#" };
        var goal = new StudyGoal { Title = "LINQ", TopicId = topic.Id, EstimatedMinutes = 60 };
        await _database.Db.SaveGoalAsync(goal, topic);
        var today = _time.GetUtcNow().UtcDateTime.Date;
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = today.AddHours(8), DurationSeconds = 20 * 60 });
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = today.AddDays(-1).AddHours(8), DurationSeconds = 10 * 60 });

        await _viewModel.InitializeAsync();

        Assert.False(_viewModel.ShowEmptyState);
        Assert.Equal(20, _viewModel.TodayMinutesValue);
        Assert.Equal(2, _viewModel.StreakDays);
        Assert.Equal(goal.Id, _viewModel.NextGoal?.Id);
        Assert.Equal("C#", _viewModel.NextGoalTopic);
        Assert.Equal("30 / 60 min", _viewModel.NextGoal?.ProgressLabel);
        // Sin meta semanal no se inventa una diaria: el anillo va vacío y muestra los minutos de hoy.
        Assert.False(_viewModel.HasWeeklyGoal);
        Assert.Equal(0, _viewModel.HeroRingProgress);
    }

    [Fact]
    public void SuggestTodayGoals_MixedGoals_PrefersStartedThenPriorityAndSkipsClosedAndExcluded()
    {
        var done = new StudyGoal { Title = "A", Status = GoalStatus.Completado, Priority = GoalPriority.Alta };
        var high = new StudyGoal { Title = "B", Priority = GoalPriority.Alta };
        var started = new StudyGoal { Title = "C", Status = GoalStatus.EnProgreso, Priority = GoalPriority.Baja };
        var excluded = new StudyGoal { Title = "D", Status = GoalStatus.EnProgreso, Priority = GoalPriority.Alta };
        var low = new StudyGoal { Title = "E", Priority = GoalPriority.Baja };
        var medium = new StudyGoal { Title = "F", Priority = GoalPriority.Media };

        var today = MainViewModel.SuggestTodayGoals([done, high, started, excluded, low, medium], excluded.Id, MainViewModel.TodayGoalCount);

        Assert.Equal(new[] { started, high, medium }, today);
        Assert.Same(started, MainViewModel.SuggestNextGoal([done, high, started, excluded], excluded.Id));
        Assert.Null(MainViewModel.SuggestNextGoal([done], null));
    }

    // --- Amigos ahora ---

    [Theory]
    [InlineData(0, 0, 1, 0)]
    [InlineData(1, 1, 1, 0)]
    [InlineData(2, 2, 2, 0)]
    [InlineData(4, 1, 3, 1)]
    public void DescribeFriendsNow_OtherParticipants_NamesThemAndCapsTheStack(int others, int named, int avatars, int overflow)
    {
        string[] names = ["Bea", "Carla", "Dani", "Eva"];
        var now = DateTimeOffset.UnixEpoch;
        List<RoomParticipant> people =
        [
            new(Guid.NewGuid(), "Ana", true, true, RoomPresence.Studying, now),
            // Sin latido: no cuenta como persona que estudia ahora.
            new(Guid.NewGuid(), "Zoe", false, false, RoomPresence.Disconnected, now),
            .. names.Take(others).Select(n => new RoomParticipant(Guid.NewGuid(), n, false, false, RoomPresence.Studying, now)),
        ];

        var state = MainViewModel.DescribeFriendsNow(RoomsFakeData.State(participants: people), default);

        // Se nombra a las primeras personas; nunca a una misma ni a quien no tiene latido. Con muchas, «y N más».
        Assert.All(names.Take(named), n => Assert.Contains(n, state.Text));
        Assert.All(names.Skip(named), n => Assert.DoesNotContain(n, state.Text));
        Assert.DoesNotContain("Ana", state.Text);
        Assert.DoesNotContain("Zoe", state.Text);
        if (others > named && named > 0) Assert.Contains((others - named).ToString(CultureInfo.CurrentCulture), state.Text);
        Assert.Equal(avatars, state.Avatars.Count);
        Assert.Equal(others == 0, state.Avatars.All(a => a.IsSelf));
        Assert.Equal(overflow, state.Overflow);
    }

    [Fact]
    public async Task InitializeAsync_ActiveRoom_ReadsCachedRoomAndUnsubscribesOnSuspend()
    {
        var rooms = new FakeRoomsService { HasActiveRoom = true, CurrentRoom = RoomsFakeData.State() };
        var gate = new ActiveRoomGate();
        var lazy = new Lazy<IRoomsService>(() => rooms);
        var withoutRoom = Create(NewSession(), gate, lazy);

        // Sin sala activa, Hoy no crea el servicio de salas (ni Conexion) en el arranque.
        await withoutRoom.InitializeAsync();
        Assert.False(lazy.IsValueCreated);
        Assert.False(withoutRoom.HasFriendsNow);
        withoutRoom.Suspend();

        gate.Set(true);
        var viewModel = Create(NewSession(), gate, lazy);
        await viewModel.InitializeAsync();
        Assert.True(viewModel.HasFriendsNow);
        Assert.Equal(1, rooms.Subscribers);
        Assert.Equal(0, rooms.GetCurrentCalls + rooms.RefreshCalls);
        await viewModel.OpenRoomCommand.ExecuteAsync();
        Assert.Equal(RoomViewModel.Route, _navigation.Navigations[^1].Route);

        viewModel.Suspend();
        Assert.Equal(0, rooms.Subscribers);
    }

    [Fact]
    public async Task InitializeAsync_SessionInProgress_ShowsLiveTimeAndMinutes()
    {
        var goal = new StudyGoal { Title = "LINQ", EstimatedMinutes = 90 };
        await _database.Db.SaveGoalAsync(goal);
        var session = NewSession();
        session.SelectGoal(goal);
        await session.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(28) + TimeSpan.FromSeconds(14));
        var viewModel = Create(session);

        await viewModel.InitializeAsync();
        viewModel.Suspend();

        Assert.Equal("00:28:14", viewModel.ActiveSessionElapsed);
        Assert.Equal("28 / 90 min", viewModel.ActiveSessionMinutes);
        Assert.False(viewModel.HasNextGoal);
    }

    // --- Estado de la tarjeta «Sesión en curso» ---

    private async Task<StudySessionService> StartSessionAsync()
    {
        var goal = new StudyGoal { Title = "LINQ", EstimatedMinutes = 90 };
        await _database.Db.SaveGoalAsync(goal);
        var session = NewSession();
        session.SelectGoal(goal);
        await session.StartAsync();
        return session;
    }

    [Fact]
    public async Task SessionStateChanged_AfterSuspend_DoesNotNotify()
    {
        var session = await StartSessionAsync();
        var viewModel = Create(session);
        await viewModel.InitializeAsync();
        viewModel.Suspend();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await session.TogglePauseAsync();

        Assert.Empty(changed);
    }

    [Fact]
    public async Task InitializeAsync_PomodoroInBreak_MinutesExcludeBreakButClockShowsTotal()
    {
        var goal = new StudyGoal { Title = "LINQ", EstimatedMinutes = 90 };
        await _database.Db.SaveGoalAsync(goal);
        var session = NewSession();
        session.SetMode(SessionMode.Pomodoro, PomodoroPlan.Default);
        session.SelectGoal(goal);
        await session.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(28));
        var viewModel = Create(session);

        await viewModel.InitializeAsync();
        viewModel.Suspend();

        Assert.Equal("00:28:00", viewModel.ActiveSessionElapsed);
        Assert.Equal("25 / 90 min", viewModel.ActiveSessionMinutes);
    }

    [Fact]
    public async Task InitializeAsync_AfterBackupRestored_ShowsRestoredGoal()
    {
        await _database.Db.SaveGoalAsync(new StudyGoal { Title = "Actual", EstimatedMinutes = 30 });
        await _viewModel.InitializeAsync();
        var other = new TestDatabase();
        var backup = Path.Combine(Path.GetTempPath(), "StudyFlowTests", $"{Guid.NewGuid():N}.db3");
        try
        {
            await other.Db.SaveGoalAsync(new StudyGoal { Title = "Copiado", EstimatedMinutes = 30 });
            await other.Db.BackupToAsync(backup);
        }
        finally { await other.DisposeAsync(); }

        await _database.Db.RestoreFromAsync(backup);
        File.Delete(backup);
        _viewModel.Suspend();
        await _viewModel.InitializeAsync();

        Assert.Equal("Copiado", _viewModel.NextGoal?.Title);
    }

    // --- Banner de logros ---

    private async Task FinishSessionWithAchievementAsync()
    {
        await Achievements.EvaluateAsync(); // catálogo ya incorporado: lo siguiente no es histórico
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        var session = NewSession();
        session.SelectGoal(goal);
        await session.StartAsync();
        _time.Advance(TimeSpan.FromSeconds(30));
        await session.FinishAsync();
    }
}