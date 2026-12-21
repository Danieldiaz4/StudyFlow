using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Sesión local con una sala de estudio en curso: no se puede iniciar y lo explica la pantalla.</summary>
public sealed class SessionViewModelRoomTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));
    private readonly FakePomodoroAlertPlatform _alerts = new();
    private readonly ActiveRoomGate _gate = new();
    private readonly StudyGoal _goal = new() { Title = "Cálculo" };

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task InRoom_SessionCannotStart_AndExplainsWhy()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var session = new StudySessionService(_database.Db, _time, _alerts, NullLogger<StudySessionService>.Instance,
            achievements: null, sharing: null, rooms: _gate);
        session.SelectGoal(_goal);
        _gate.Set(true);
        var achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        var vm = new SessionViewModel(_database.Db, session, new PomodoroSettingsService(new FakePreferences()), _alerts,
            new FakeDialogService(), new FakeHapticService(), _time, NullLogger<SessionViewModel>.Instance, achievements,
            new FakeNavigationService(), new FakeAccessibilityAnnouncer(), new CelebrationInbox(achievements), new KeyboardShortcutDispatcher(), new StudyStatsService(_database.Db, _time));

        await vm.InitializeAsync();

        Assert.True(vm.IsBlockedByRoom);
        Assert.Equal(SessionViewModel.BlockedByRoomMessage, vm.StatusLabel);
        Assert.False(vm.StartCommand.CanExecute(null));
    }
}
