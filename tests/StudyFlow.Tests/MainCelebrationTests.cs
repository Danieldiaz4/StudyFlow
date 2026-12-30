using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Banner de logros en Inicio: fusión de lotes, anuncios, sesión activa y fallo de la recuperación.</summary>
public sealed class MainCelebrationTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly AchievementService _achievements;

    public MainCelebrationTests() => _achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudySessionService NewSession(DBManager? db = null) =>
        new(db ?? _database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance, _achievements);

    private MainViewModel Create(StudySessionService session, IAchievementService? achievements = null)
    {
        var service = achievements ?? _achievements;
        return new(
            session, new StudyStatsService(_database.Db, _time, service), _database.Db,
            _navigation, _time, NullLogger<MainViewModel>.Instance, service, _announcer, new CelebrationInbox(service), new KeyboardShortcutDispatcher(), new FakeHapticService());
    }

    /// <summary>Sesión de un minuto que terminó <paramref name="daysAgo"/> días antes, sin evaluar logros.</summary>
    private Task SaveSessionAsync(int daysAgo) => _database.Db.SaveSessionAsync(new StudySession
    {
        GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-daysAgo), DurationSeconds = 60
    });

    [Fact]
    public async Task InitializeAsync_RepeatedWithSameBanner_AnnouncesOnlyOnce()
    {
        await _achievements.EvaluateAsync();
        await SaveSessionAsync(1);
        var viewModel = Create(NewSession());

        await viewModel.InitializeAsync();
        await viewModel.InitializeAsync();
        viewModel.Suspend();

        Assert.True(viewModel.HasCelebration);
        Assert.Equal(["Has desbloqueado un logro: Primera sesión."], _announcer.Messages);
    }

    [Fact]
    public async Task InitializeAsync_SessionInProgress_DoesNotAnnounceOrShowBanner()
    {
        await _achievements.EvaluateAsync();
        await SaveSessionAsync(1);
        var goal = new StudyGoal { Title = "Otra" };
        await _database.Db.SaveGoalAsync(goal);
        var running = NewSession();
        running.SelectGoal(goal);
        await running.StartAsync();

        var viewModel = Create(NewSession());
        await viewModel.InitializeAsync();
        viewModel.Suspend();

        Assert.False(viewModel.HasCelebration);
        Assert.Empty(_announcer.Messages);
        Assert.Contains(await _database.Db.GetAchievementUnlocksAsync(), u => !u.CelebrationConsumed);
    }
}
