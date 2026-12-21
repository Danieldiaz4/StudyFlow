using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class HeatmapDataTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task AddSessionAsync(DateTime utc, int seconds) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = "g", StartedAtUtc = utc, DurationSeconds = seconds });

    [Theory]
    [InlineData(3, 29, 1, 23)]
    [InlineData(10, 25, 2, 25)]
    public async Task GetDailyStudySecondsAsync_MadridClockChange_CountsTheWholeLocalDayOnly(
        int month, int date, int initialOffset, int hours)
    {
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var day = new DateTime(2026, month, date);
        var startUtc = DateTime.SpecifyKind(day, DateTimeKind.Utc).AddHours(-initialOffset);
        var endUtc = startUtc.AddHours(hours);
        await AddSessionAsync(startUtc.AddTicks(-1), 10);
        await AddSessionAsync(startUtc, 31);
        await AddSessionAsync(endUtc.AddTicks(-1), 30);
        await AddSessionAsync(endUtc, 10);

        var days = await _database.Db.GetDailyStudySecondsAsync(day, day, madrid);

        Assert.Single(days);
        Assert.Equal((61, 2), days[day]);
    }

    [Fact]
    public async Task GetDailyStudySecondsAsync_MultipleDays_OmitsEmptyDaysAndCountsBothEndpoints()
    {
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await AddSessionAsync(start, 15);
        await AddSessionAsync(start.AddDays(1), 0);
        await AddSessionAsync(start.AddDays(2).AddHours(12), 90);

        var days = await _database.Db.GetDailyStudySecondsAsync(start, start.AddDays(2), TimeZoneInfo.Utc);

        Assert.Equal(2, days.Count);
        Assert.Equal((15, 1), days[start]);
        Assert.Equal((90, 1), days[start.AddDays(2)]);
    }
}
