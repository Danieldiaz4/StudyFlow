using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Compartir automático: solo desbloqueos nuevos y no históricos, metas semanales al pasar a cumplidas en la semana
/// actual, copia de los ajustes para usar sin red y aislamiento de los avisos ante fallos.
/// </summary>
public sealed class SharingServiceTriggersTests : IAsyncDisposable
{
    private const string Achievement = SharingTestData.FirstSession;
    private static readonly Guid Ana = SharingTestData.Ana;
    private readonly SharingHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private async Task<StudySession> SaveSessionAsync(DateTime startedUtc, int seconds)
    {
        var session = new StudySession { GoalId = "goal-1", StartedAtUtc = startedUtc, DurationSeconds = seconds };
        await _h.Db.SaveSessionAsync(session);
        return session;
    }

    private Task SetGlobalGoalAsync(int minutes) =>
        _h.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Id = WeeklyGoal.GlobalId, Minutes = minutes },
            SharingTestData.ThisMonday.ToDateTime(TimeOnly.MinValue));

    // ---------- Logros nuevos ----------

    [Fact]
    public async Task AchievementsUnlocked_NewUnlockWithAutoShare_QueuesPublish()
    {
        await _h.UnlockAsync(Achievement);
        _h.PrivacyAnswers(achievements: true, weeklyGoals: false);
        _h.GoOffline();

        _h.Service.AchievementsUnlocked(new[] { Achievement });
        await _h.Service.WhenIdleAsync();

        var row = Assert.Single(await _h.QueueAsync());
        Assert.Equal(SocialOutboxOperation.Publish, row.Operation);
        Assert.Equal(SocialPostKind.Achievement, row.Kind);
        Assert.Equal(Achievement, row.AchievementId);
        Assert.Equal(SharingTestData.PostIdFor(Ana, Achievement).ToString("D"), row.PostId);
        Assert.Equal(SharingTestData.Now.UtcDateTime, row.OccurredAtUtc);
    }

    [Fact]
    public async Task AchievementsUnlocked_HistoricalUnlock_IsNotQueued()
    {
        await _h.UnlockAsync(Achievement, historical: true);
        _h.PrivacyAnswers(achievements: true, weeklyGoals: true);

        _h.Service.AchievementsUnlocked(new[] { Achievement });
        await _h.Service.WhenIdleAsync();

        Assert.Empty(await _h.QueueAsync());
        Assert.Empty(_h.Handler.Calls);
    }

    [Fact]
    public async Task AchievementsUnlocked_SameAchievementTwice_KeepsSingleRow()
    {
        await _h.UnlockAsync(Achievement);
        _h.PrivacyAnswers(achievements: true, weeklyGoals: false);
        _h.PrivacyAnswers(achievements: true, weeklyGoals: false);
        _h.GoOffline();

        _h.Service.AchievementsUnlocked(new[] { Achievement });
        _h.Service.AchievementsUnlocked(new[] { Achievement });
        await _h.Service.WhenIdleAsync();

        Assert.Single(await _h.QueueAsync());
    }

    [Fact]
    public async Task AchievementsUnlocked_NoNetworkUsesLastKnownSettingsFromPreferences()
    {
        // Los ajustes se conocieron antes (espejo en Preferences) y ahora no hay red para volver a leerlos.
        _h.Friends.RaisePrivacyChanged(Ana, new PrivacySettings(true, AutoShareAchievements: true));
        Assert.True(_h.Preferences.ContainsKey(SharingService.AutoShareMirrorKey));
        _h.Friends.PrivacyResults.Enqueue(FriendsResult<PrivacySettings>.From(FriendsResult.Failure(FriendsResultStatus.NoNetwork)));
        await _h.UnlockAsync(Achievement);
        _h.GoOffline();

        _h.Service.AchievementsUnlocked(new[] { Achievement });
        await _h.Service.WhenIdleAsync();

        Assert.Single(await _h.QueueAsync());
    }

    // ---------- Meta semanal ----------

    [Fact]
    public async Task StudySessionFinished_WeeklyGoalJustMet_QueuesWeeklyGoal()
    {
        await SetGlobalGoalAsync(60);
        var session = await SaveSessionAsync(SharingTestData.Now.AddHours(-1).UtcDateTime, 3600);
        _h.PrivacyAnswers(achievements: false, weeklyGoals: true);
        _h.GoOffline();

        _h.Service.StudySessionFinished(session);
        await _h.Service.WhenIdleAsync();

        var row = Assert.Single(await _h.QueueAsync());
        Assert.Equal(SocialPostKind.WeeklyGoal, row.Kind);
        Assert.Equal(SocialOutboxOperation.Publish, row.Operation);
        Assert.Equal("2026-11-09", row.WeekStart);
        Assert.Equal(60, row.GoalMinutes);
        Assert.Null(row.AchievementId);
        Assert.Equal(SocialPostId.ForWeeklyGoal(Ana, SharingTestData.ThisMonday).ToString("D"), row.PostId);
    }

    [Fact]
    public async Task StudySessionFinished_GoalAlreadyMetBefore_IsNotQueued()
    {
        await SetGlobalGoalAsync(60);
        await SaveSessionAsync(new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc), 3600);
        var session = await SaveSessionAsync(SharingTestData.Now.AddHours(-1).UtcDateTime, 60);
        _h.PrivacyAnswers(achievements: false, weeklyGoals: true);

        _h.Service.StudySessionFinished(session);
        await _h.Service.WhenIdleAsync();

        Assert.Empty(await _h.QueueAsync());
    }

    // ---------- Avisos que no deben romper el flujo de estudio ni de logros ----------

    [Fact]
    public async Task StudySessionService_SharingThrows_FinishStillSavesSession()
    {
        var goal = new StudyGoal { Title = "LINQ" };
        var service = new StudySessionService(_h.Db, _h.Time, new FakePomodoroAlertPlatform(),
            NullLogger<StudySessionService>.Instance, sharing: new ThrowingSharingSignals());
        service.SelectGoal(goal);
        await service.StartAsync();
        _h.Time.Advance(TimeSpan.FromSeconds(60));

        var session = await service.FinishAsync();

        Assert.Equal(60, session.DurationSeconds);
        Assert.Single(await _h.Db.GetSessionsForGoalAsync(goal.Id));
    }

    [Fact]
    public async Task AchievementService_WithRealSharingService_QueuesOnceAcrossEvaluations()
    {
        var service = new AchievementService(_h.Db, _h.Time, new AchievementEvaluator(), _h.Service);
        _h.PrivacyAnswers(achievements: true, weeklyGoals: false);
        _h.GoOffline();
        await service.EvaluateAsync();
        await SaveSessionAsync(SharingTestData.Now.AddMinutes(-5).UtcDateTime, 60);

        await service.EvaluateAsync();
        await service.EvaluateAsync();
        await _h.Service.WhenIdleAsync();

        Assert.Single(await _h.QueueAsync());
        // Un solo aviso: una sola consulta de ajustes (los logros ya conocidos no vuelven a encolarse).
        Assert.Equal(1, _h.Friends.PrivacyCalls);
    }
}
