using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// <see cref="StudyFlow.Data.DBManager.GetSessionsOverlappingAsync"/> para los retos: solapes con el periodo [10:00, 11:00) UTC,
/// margen de 24 h hacia atrás y sesiones de duración cero.
/// </summary>
public sealed class DBManagerGetSessionsOverlappingTests : IAsyncDisposable
{
    private static readonly DateTime From = new(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 11, 15, 11, 0, 0, DateTimeKind.Utc);

    private readonly TestDatabase _database = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Theory]
    [InlineData(-30, 3600, true)]          // Empieza antes y termina dentro.
    [InlineData(-60, 3600, false)]         // Termina justo en el inicio del periodo.
    [InlineData(-25 * 60, 26 * 3600, false)] // Termina dentro, pero empezó fuera del margen de 24 h.
    [InlineData(30, 0, false)]             // Duración cero.
    public async Task GetSessionsOverlappingAsync_SingleSession_IncludedOnlyWhenItOverlaps(int startMinutesFromFrom,
        int durationSeconds, bool included)
    {
        await _database.Db.SaveSessionAsync(new StudySession
        {
            Id = Guid.NewGuid().ToString("D"), GoalId = "goal-test",
            StartedAtUtc = From.AddMinutes(startMinutesFromFrom), DurationSeconds = durationSeconds
        });

        var sessions = await _database.Db.GetSessionsOverlappingAsync(From, To);

        Assert.Equal(included ? 1 : 0, sessions.Count);
    }
}
