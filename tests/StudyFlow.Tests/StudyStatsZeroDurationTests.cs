using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Una sesión de 0 s se guarda en el historial, pero no cuenta como día activo ni como sesión de la semana.</summary>
public sealed class StudyStatsZeroDurationTests : IAsyncDisposable
{
    // Miércoles 14/10/2026 a las 10:00 (zona local UTC en FakeTimeProvider).
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Today = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDatabase _database = new();
    private readonly StudyStatsService _service;

    public StudyStatsZeroDurationTests() => _service = new StudyStatsService(_database.Db, new FakeTimeProvider(Now));

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task AddSessionAsync(DateTime startUtc, int seconds) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = "g", StartedAtUtc = startUtc, DurationSeconds = seconds });

    [Fact]
    public async Task GetStatsAsync_ZeroSecondSessionToday_DoesNotExtendStreak()
    {
        await AddSessionAsync(Today.AddDays(-2).AddHours(9), 60);
        await AddSessionAsync(Today.AddDays(-1).AddHours(9), 60);
        await AddSessionAsync(Today.AddHours(8), 0);

        var stats = await _service.GetStatsAsync();

        Assert.Equal(2, stats.StreakDays);
    }

    [Fact]
    public async Task GetFirstWeekStartAsync_OnlyZeroSecondSessions_ReturnsNullLikeEmptyDatabase()
    {
        await AddSessionAsync(Today.AddDays(-30).AddHours(8), 0);
        await AddSessionAsync(Today.AddHours(8), 0);

        Assert.Null(await _service.GetFirstWeekStartAsync());
    }
}
