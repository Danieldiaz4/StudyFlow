using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class AchievementServiceTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly ZoneTimeProvider _time = new(Start);
    private readonly AchievementService _service;
    private readonly StudyGoal _goal = new() { Title = "LINQ" };

    public AchievementServiceTests() => _service = new AchievementService(_database.Db, _time, new AchievementEvaluator());

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task AddSessionAsync(DateTimeOffset startedAt, int seconds = 60) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = _goal.Id, StartedAtUtc = startedAt.UtcDateTime, DurationSeconds = seconds });

    private static AchievementProgress Item(AchievementEvaluation evaluation, string id) =>
        Assert.Single(evaluation.Progress, p => p.Definition.Id == id);

    [Fact]
    public async Task EvaluateAsync_FirstEvaluationWithHistory_RecognizesHistoricallyWithoutCelebration()
    {
        await AddSessionAsync(Start.AddDays(-1));
        // Una BD v7 con sesiones deja el catálogo sin incorporar (CatalogVersion = 0): simulado en el archivo.
        _database.ExecuteRaw("UPDATE AchievementEvaluationState SET CatalogVersion = 0 WHERE Id = 1");

        var evaluation = await _service.EvaluateAsync();

        var unlock = Item(evaluation, "first-session").Unlock;
        Assert.NotNull(unlock);
        Assert.True(unlock.IsHistorical);
        Assert.True(unlock.CelebrationConsumed);
        Assert.Empty((await _service.ClaimCelebrationsAsync()).AchievementIds);
        Assert.Equal(AchievementCatalog.Version, (await _database.Db.GetAchievementEvaluationStateAsync()).CatalogVersion);
    }

    [Fact]
    public async Task EvaluateAsync_UnlockAfterCatalogIncorporated_IsCelebratedExactlyOnce()
    {
        await _service.EvaluateAsync();
        await AddSessionAsync(Start.AddMinutes(-5));

        var evaluation = await _service.EvaluateAsync();

        var unlock = Item(evaluation, "first-session").Unlock;
        Assert.NotNull(unlock);
        Assert.False(unlock.IsHistorical);
        Assert.Equal(Start.UtcDateTime, unlock.RecognizedAtUtc);
        Assert.Equal(["first-session"], (await _service.ClaimCelebrationsAsync()).AchievementIds);
        Assert.Empty((await _service.ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task EvaluateAsync_CatalogRaisedOnUpdate_NewAchievementsAlreadyMetAreHistoricalAndNotShared()
    {
        for (var i = 1; i <= 7; i++) await AddSessionAsync(Start.AddDays(-i));
        await _service.EvaluateAsync();
        // Como lo dejó la versión con el catálogo 1: sin la racha de 7, que aún no existía.
        _database.ExecuteRaw("DELETE FROM AchievementUnlock WHERE AchievementId = 'streak-7'");
        _database.ExecuteRaw("UPDATE AchievementUnlock SET IsHistorical = 0, CelebrationConsumed = 1");
        _database.ExecuteRaw("UPDATE AchievementEvaluationState SET CatalogVersion = 1 WHERE Id = 1");
        var signals = new RecordingSharingSignals();
        var updated = new AchievementService(_database.Db, _time, new AchievementEvaluator(), signals);

        var evaluation = await updated.EvaluateAsync();

        Assert.True(Item(evaluation, "streak-7").Unlock!.IsHistorical);
        Assert.False(Item(evaluation, "streak-3").Unlock!.IsHistorical);
        Assert.Empty((await updated.ClaimCelebrationsAsync()).AchievementIds);
        Assert.Empty(signals.Unlocks);

        // Lo que se consigue después sí es nuevo.
        for (var i = 0; i < 3; i++) await AddSessionAsync(Start.AddMinutes(-60 + i));
        Assert.Equal(["sessions-10"], (await updated.ClaimCelebrationsAsync()).AchievementIds);
        Assert.Equal(["sessions-10"], Assert.Single(signals.Unlocks));
    }

    [Fact]
    public async Task EvaluateAsync_NewSessionAfterCache_RecalculatesProgress()
    {
        var first = await _service.EvaluateAsync();
        await AddSessionAsync(Start.AddMinutes(-5), 90);

        var second = await _service.EvaluateAsync();

        Assert.NotSame(first, second);
        Assert.Equal(90, Item(second, "hours-10").Current);
    }

    [Fact]
    public async Task EvaluateAsync_Concurrent_StoresEachUnlockOnce()
    {
        await _service.EvaluateAsync();
        await AddSessionAsync(Start.AddMinutes(-5));

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _service.EvaluateAsync()));

        Assert.Single(await _database.Db.GetAchievementUnlocksAsync());
        Assert.Equal(["first-session"], (await _service.ClaimCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task EvaluateAsync_WeeklyGoalRaisedAfterUnlock_DoesNotRevoke()
    {
        var stats = new StudyStatsService(_database.Db, _time, _service);
        await _service.EvaluateAsync();
        await AddSessionAsync(Start.AddMinutes(-30), 30 * 60);

        await stats.SaveWeeklyGoalAsync(null, 30);
        Assert.NotNull(Item(await _service.EvaluateAsync(), "weekly-goal").Unlock);

        await stats.SaveWeeklyGoalAsync(null, 600);
        var evaluation = await _service.EvaluateAsync();

        Assert.NotNull(Item(evaluation, "weekly-goal").Unlock);
        Assert.Equal(1, Item(evaluation, "weekly-goal").Progress);
    }

    [Fact]
    public async Task DeleteGoalAsync_AfterUnlock_KeepsPermanentUnlock()
    {
        await _database.Db.SaveGoalAsync(_goal);
        await AddSessionAsync(Start.AddHours(-1));
        Assert.NotNull(Item(await _service.EvaluateAsync(), "first-session").Unlock);

        await _database.Db.DeleteGoalAsync(_goal);
        var after = await _service.EvaluateAsync();

        // Los desbloqueos son permanentes: no dependen de que sigan existiendo las sesiones que los produjeron.
        Assert.NotNull(Item(after, "first-session").Unlock);
        Assert.Contains(await _database.Db.GetAchievementUnlocksAsync(), u => u.AchievementId == "first-session");
    }

    [Fact]
    public async Task FinishAsync_AchievementEvaluationFails_KeepsSavedSessionAndLeavesRevisionPending()
    {
        await _database.Db.SaveGoalAsync(_goal);
        await _service.EvaluateAsync();
        var session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(),
            NullLogger<StudySessionService>.Instance, new ThrowingAchievementService());
        session.SelectGoal(_goal);
        await session.StartAsync();
        _time.Now += TimeSpan.FromSeconds(5);

        var saved = await session.FinishAsync();

        Assert.Equal(5, saved.DurationSeconds);
        Assert.False(session.HasStarted);
        Assert.Single(await _database.Db.GetSessionsForGoalAsync(_goal.Id));
        var state = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.NotEqual(state.DataRevision, state.ProcessedRevision);

        // Recuperación: la siguiente evaluación (al abrir Inicio o el perfil) concede y celebra el logro.
        Assert.Equal(["first-session"], (await _service.ClaimCelebrationsAsync()).AchievementIds);
    }

    /// <summary>Reloj con zona local y hora modificables.</summary>
    private sealed class ZoneTimeProvider(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => Zone;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.UtcTicks;
    }
}

/// <summary>Servicio de logros que siempre falla, para comprobar que el guardado de sesión no depende de él.</summary>
public sealed class ThrowingAchievementService : IAchievementService
{
    public int DataGeneration => 0;
    public Task<AchievementEvaluation> EvaluateAsync() => throw new InvalidOperationException("fallo simulado");
    public Task<AchievementProfile> GetProfileAsync() => throw new InvalidOperationException("fallo simulado");
    public Task SaveAliasAsync(string? alias, int? expectedGeneration = null) => throw new InvalidOperationException("fallo simulado");
    public Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null) => throw new InvalidOperationException("fallo simulado");
    public Task<CelebrationBatch> ClaimCelebrationsAsync() => throw new InvalidOperationException("fallo simulado");
    public Task DeleteCustomAsync(string id) => throw new InvalidOperationException("fallo simulado");
    public void Invalidate() { }
}
