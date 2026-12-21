using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Una sala en curso aplaza la celebración de logros sin consumirla; al cerrar la sala se entrega una vez.</summary>
public sealed class DBManagerActiveRoomClaimTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task ClaimCelebrations_WithActiveRoom_DefersWithoutConsuming_ThenDeliversOnce()
    {
        await _database.Db.CommitAchievementEvaluationAsync(0, _database.Db.DataGeneration,
            [new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = DateTime.UtcNow }]);
        await _database.Db.SaveActiveRoomSessionAsync(new ActiveRoomSession
        {
            RoomId = Guid.NewGuid().ToString("D"),
            AccountId = Guid.NewGuid().ToString("D"),
            GoalId = "goal",
            JoinedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        });

        Assert.Empty((await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
        Assert.False(Assert.Single(await _database.Db.GetAchievementUnlocksAsync()).CelebrationConsumed);

        await _database.Db.DeleteActiveRoomSessionAsync();

        Assert.Equal(["first-session"], (await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
        Assert.Empty((await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
    }
}
