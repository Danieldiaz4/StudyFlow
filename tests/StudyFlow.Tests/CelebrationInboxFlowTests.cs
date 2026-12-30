using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>
/// Inicio y Sesión comparten el mismo <see cref="CelebrationInbox"/>: lo que una reclama y no llega a mostrar,
/// la otra lo presenta en su siguiente visita visible.
/// </summary>
public sealed class CelebrationInboxFlowTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly FakePreferences _preferences = new();
    private readonly FakePomodoroAlertPlatform _alerts = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeHapticService _haptics = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly PomodoroSettingsService _settings;
    private readonly StudyGoal _goal = new() { Title = "LINQ" };

    public CelebrationInboxFlowTests() => _settings = new PomodoroSettingsService(_preferences);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private GatedAchievementService NewAchievements() =>
        new(new AchievementService(_database.Db, _time, new AchievementEvaluator()));

    private StudySessionService NewSession(IAchievementService achievements) =>
        new(_database.Db, _time, _alerts, NullLogger<StudySessionService>.Instance, achievements);

    private SessionViewModel NewSessionPage(StudySessionService session, IAchievementService achievements, CelebrationInbox inbox)
    {
        var viewModel = new SessionViewModel(_database.Db, session, _settings, _alerts, _dialogs, _haptics, _time,
            NullLogger<SessionViewModel>.Instance, achievements, _navigation, _announcer, inbox, new KeyboardShortcutDispatcher(), new StudyStatsService(_database.Db, _time));
        viewModel.ApplyQueryAttributes(new Dictionary<string, object> { [SessionViewModel.GoalParameter] = _goal });
        return viewModel;
    }

    private MainViewModel NewMainPage(StudySessionService session, IAchievementService achievements, CelebrationInbox inbox) =>
        new(session, new StudyStatsService(_database.Db, _time, achievements), _database.Db,
            _navigation, _time, NullLogger<MainViewModel>.Instance, achievements, _announcer, inbox, new KeyboardShortcutDispatcher(), new FakeHapticService());

    [Fact]
    public async Task MainPage_OpenedAfterSessionLeftDuringClaim_ShowsBatchFromSharedInbox()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var achievements = NewAchievements();
        var inbox = new CelebrationInbox(achievements);
        var session = NewSession(achievements);
        var sessionPage = NewSessionPage(session, achievements, inbox);
        await sessionPage.InitializeAsync();
        await sessionPage.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(10));
        achievements.ClaimStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        achievements.ClaimGate = new TaskCompletionSource();

        var finishing = sessionPage.FinishCommand.ExecuteAsync();
        await achievements.ClaimStarted.Task;
        sessionPage.Suspend(); // el usuario sale de Sesión mientras se reclama
        achievements.ClaimGate.SetResult();
        await finishing;

        var mainPage = NewMainPage(session, achievements, inbox);
        await mainPage.InitializeAsync();
        mainPage.Suspend();

        Assert.True(mainPage.HasCelebration);
        Assert.Equal("Has desbloqueado un logro", mainPage.CelebrationText);
        Assert.Equal("Primera sesión", mainPage.CelebrationDetail);
        Assert.Equal(["Has desbloqueado un logro: Primera sesión."], _announcer.Messages);
        Assert.False(sessionPage.HasCelebration);
    }
}
