using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Banner de logros en Sesión: fallos de evaluación y reclamación, anuncios, fusión de lotes y salida de la página.</summary>
public sealed class SessionCelebrationTests : IAsyncDisposable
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

    public SessionCelebrationTests() => _settings = new PomodoroSettingsService(_preferences);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudySessionService NewSession(IAchievementService? achievements = null) =>
        new(_database.Db, _time, _alerts, NullLogger<StudySessionService>.Instance, achievements);

    private SessionViewModel Create(StudySessionService session, IAchievementService achievements, CelebrationInbox? inbox = null)
    {
        var viewModel = new SessionViewModel(_database.Db, session, _settings, _alerts, _dialogs, _haptics, _time,
            NullLogger<SessionViewModel>.Instance, achievements, _navigation, _announcer, inbox ?? new CelebrationInbox(achievements), new KeyboardShortcutDispatcher(), new StudyStatsService(_database.Db, _time));
        viewModel.ApplyQueryAttributes(new Dictionary<string, object> { [SessionViewModel.GoalParameter] = _goal });
        return viewModel;
    }

    private AchievementService NewAchievements() => new(_database.Db, _time, new AchievementEvaluator());

    /// <summary>Sesión de un minuto que empezó <paramref name="daysAgo"/> días antes, guardada sin evaluar logros.</summary>
    private Task SeedSessionAsync(int daysAgo) => _database.Db.SaveSessionAsync(new StudySession
    {
        GoalId = _goal.Id, StartedAtUtc = Now.UtcDateTime.AddDays(-daysAgo).AddMinutes(-daysAgo), DurationSeconds = 60
    });

    [Fact]
    public async Task FinishCommand_ClaimFails_KeepsSessionWithoutErrorOrDuplicate()
    {
        await _database.Db.SaveGoalAsync(_goal);
        var viewModel = Create(NewSession(new ThrowingAchievementService()), new ThrowingAchievementService());
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(10));

        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Empty(_dialogs.Alerts);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Single(viewModel.History);
        Assert.Single(await _database.Db.GetSessionsForGoalAsync(_goal.Id));
        Assert.False(viewModel.HasCelebration);
    }

    [Fact]
    public async Task FinishCommand_EvaluationFailsWhileSaving_CelebratesWhenClaimRecovers()
    {
        await _database.Db.SaveGoalAsync(_goal);
        // La evaluación al guardar falla (la revisión queda pendiente); la reclamación posterior evalúa de nuevo y celebra.
        var achievements = new GatedAchievementService(NewAchievements())
        {
            EvaluateError = new InvalidOperationException("evaluación simulada")
        };
        var viewModel = Create(NewSession(achievements), achievements);
        await viewModel.InitializeAsync();
        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(10));

        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.Empty(_dialogs.Alerts);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Single(viewModel.History);
        // Comprueba que la evaluación al guardar falló de verdad (y no se saltó), no solo que la reclamación celebró.
        Assert.Equal(1, achievements.EvaluateFailures);
        // La reclamación evalúa de nuevo: la revisión que falló al guardar queda procesada.
        var state = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.Equal(state.DataRevision, state.ProcessedRevision);
        Assert.True(viewModel.HasCelebration);
        Assert.Equal("Has desbloqueado un logro", viewModel.CelebrationText);
        Assert.Equal(["Has desbloqueado un logro: Primera sesión."], _announcer.Messages);
    }

    [Fact]
    public async Task FinishCommand_SecondSessionAfterSummary_ShowsOnlyItsOwnBatch()
    {
        await _database.Db.SaveGoalAsync(_goal);
        // Ocho sesiones previas: «Primera sesión» se celebra al abrir la pantalla y la segunda sesión real llega a 10 («10 sesiones»).
        for (var i = 0; i < 8; i++) await SeedSessionAsync(1);
        var achievements = NewAchievements();
        var viewModel = Create(NewSession(achievements), achievements);
        await viewModel.InitializeAsync();

        await viewModel.StartCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(10));
        await viewModel.FinishCommand.ExecuteAsync();
        Assert.Equal("Has desbloqueado un logro", viewModel.CelebrationText);

        // «Otra sesión» cierra el resumen: los logros que ya mostró no se repiten en el de la segunda sesión.
        await viewModel.AnotherSessionCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(10));
        await viewModel.FinishCommand.ExecuteAsync();
        viewModel.Suspend();

        Assert.True(viewModel.HasCelebration);
        Assert.Equal("Has desbloqueado un logro", viewModel.CelebrationText);
        Assert.Equal("10 sesiones", viewModel.CelebrationDetail);
        // El primer fin no trae logros nuevos y anuncia el resumen; el segundo anuncia solo su logro.
        Assert.Equal(
            ["Has desbloqueado un logro: Primera sesión.", "Sesión guardada: 0 minutos de estudio.", "Has desbloqueado un logro: 10 sesiones."],
            _announcer.Messages);
    }
}
