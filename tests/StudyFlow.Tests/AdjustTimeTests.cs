using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>«Ajustar tiempo»: aviso de sesión olvidada, ajuste al terminar y correcciones del historial.</summary>
public sealed class AdjustTimeTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 18, 5, 40, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeNavigationService _navigation = new();
    private readonly AchievementService _achievements;
    private readonly StudySessionService _session;
    private readonly StudyGoal _goal = new() { Title = "Teoría" };

    public AdjustTimeTests()
    {
        _achievements = new(_database.Db, _time, new AchievementEvaluator());
        _session = new(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance, _achievements);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private async Task StartAsync(TimeSpan elapsed, int freeMinutes = 0)
    {
        await _database.Db.SaveGoalAsync(_goal);
        _session.SelectGoal(_goal);
        _session.SetFreeMinutes(freeMinutes);
        await _session.StartAsync();
        _time.Advance(elapsed);
    }

    private AdjustTimeViewModel Open(StudySession? saved = null)
    {
        var form = new AdjustTimeViewModel(_session, _navigation, new FakeAccessibilityAnnouncer(), _time, NullLogger<AdjustTimeViewModel>.Instance);
        if (saved is not null) form.ApplyQueryAttributes(new Dictionary<string, object> { [AdjustTimeViewModel.SessionParameter] = saved });
        form.Initialize();
        return form;
    }

    private Task<List<StudySession>> HistoryAsync() => _database.Db.GetSessionsForGoalAsync(_goal.Id);

    // Sin límite, a las 4 h; con duración, 1 h después de cumplirse si eso es más tarde.
    [Theory]
    [InlineData(0, 240)]
    [InlineData(50, 240)]
    [InlineData(300, 360)]
    public async Task MayBeForgotten_LongRun_AsksOnceAndAgainAfterConfirming(int freeMinutes, int expectedMinutes)
    {
        await StartAsync(TimeSpan.FromMinutes(expectedMinutes - 1), freeMinutes);
        Assert.False(_session.MayBeForgotten);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_session.MayBeForgotten);

        _session.ConfirmStillStudying();
        Assert.False(_session.MayBeForgotten);
        _time.Advance(StudySessionService.ForgottenAfter);
        Assert.True(_session.MayBeForgotten);
    }

    [Fact]
    public async Task DiscardAsync_RunningSession_SavesNothingEvenAfterRestart()
    {
        await StartAsync(TimeSpan.FromHours(214));

        await _session.DiscardAsync();

        Assert.False(_session.HasStarted);
        Assert.Empty(await HistoryAsync());
        Assert.Null(await _database.Db.GetActiveSessionAsync());
    }

    [Fact]
    public async Task SaveCommand_ForgottenSession_RequiresAnEndTimeAndSavesOnlyThatTime()
    {
        await StartAsync(TimeSpan.FromHours(214));
        var form = Open();
        Assert.True(form.UsesEndTime);

        // Sin elegir nada no se guarda.
        await form.SaveCommand.ExecuteAsync();
        Assert.True(form.HasInputError);
        Assert.True(_session.HasStarted);

        // A medio escribir no vale; una hora anterior al inicio se explica al momento.
        form.EndTimeText = "19:3";
        Assert.Equal("–", form.ResultLabel);
        form.EndTimeText = "17:11";
        Assert.True(form.HasInputError);
        form.EndTimeText = "1935";
        Assert.Equal("1 h 30 min", form.ResultLabel);
        await form.SaveCommand.ExecuteAsync();

        Assert.Equal(90 * 60, Assert.Single(await HistoryAsync()).DurationSeconds);
        Assert.False(_session.HasStarted);
        Assert.Equal("..", Assert.Single(_navigation.Navigations).Route);
    }

    [Fact]
    public async Task SaveCommand_SessionWithPauses_OnlyMinutesAndNeverMoreThanMeasured()
    {
        await StartAsync(TimeSpan.FromMinutes(30));
        await _session.TogglePauseAsync();
        _time.Advance(TimeSpan.FromMinutes(20));
        await _session.TogglePauseAsync();
        _time.Advance(TimeSpan.FromMinutes(10));
        var form = Open();
        Assert.False(form.CanUseEndTime);

        form.MinutesText = "41";
        await form.SaveCommand.ExecuteAsync();
        Assert.True(form.HasInputError);

        form.MinutesText = "35";
        await form.SaveCommand.ExecuteAsync();
        Assert.Equal(35 * 60, Assert.Single(await HistoryAsync()).DurationSeconds);
    }

    [Fact]
    public async Task SavedSession_CorrectedAndDeleted_ChangesTheHistoryButKeepsAchievements()
    {
        await StartAsync(TimeSpan.FromHours(214));
        await _session.FinishAsync();
        var unlocked = (await _database.Db.GetAchievementUnlocksAsync()).Count;
        Assert.NotEqual(0, unlocked);

        var form = Open(Assert.Single(await HistoryAsync()));
        // No consta si hubo pausas: la hora de fin daría un tiempo falso.
        Assert.False(form.CanUseEndTime);
        form.MinutesText = "90";
        await form.SaveCommand.ExecuteAsync();

        var corrected = Assert.Single(await HistoryAsync());
        Assert.Equal(90 * 60, corrected.DurationSeconds);
        Assert.False(await _session.ReduceSavedAsync(corrected.Id, TimeSpan.FromHours(3)));
        await _session.DeleteSavedAsync(corrected.Id);
        await _achievements.EvaluateAsync();
        Assert.Empty(await HistoryAsync());
        Assert.Equal(unlocked, (await _database.Db.GetAchievementUnlocksAsync()).Count);
    }
}
