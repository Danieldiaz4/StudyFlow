using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class WelcomeTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakePreferences _preferences = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);

    private WelcomeService Create() =>
        new(_database.Db, _preferences, new StudyStatsService(_database.Db, _time));

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task ShouldShowAsync_EmptyThenPopulated_OnlyBeforeFirstTopic()
    {
        var service = Create();
        Assert.True(await service.ShouldShowAsync());
        var topic = new StudyTopic { Name = "Álgebra" };
        var goal = new StudyGoal { Title = "Matrices", TopicId = topic.Id };
        await _database.Db.SaveGoalAsync(goal, topic);
        Assert.False(await service.ShouldShowAsync());
        await _database.Db.DeleteGoalAsync(goal);
        Assert.False(await Create().ShouldShowAsync());
    }

    [Fact]
    public async Task Complete_WithoutGoal_PersistsAcrossInstances()
    {
        var service = Create();
        service.Complete();
        Assert.False(await Create().ShouldShowAsync());
        Assert.Empty(await _database.Db.GetTopicsAsync());
    }

    [Fact]
    public async Task SetWeeklyGoalAsync_InvalidInput_PreservesPreviousTarget()
    {
        var service = Create();
        Assert.True(await service.SetWeeklyGoalAsync(" 150 "));
        foreach (var invalid in new[] { "", "abc", "0", "10081" })
            Assert.False(await service.SetWeeklyGoalAsync(invalid));
        var target = Assert.Single(await _database.Db.GetWeeklyGoalsAsync());
        Assert.Null(target.TopicId);
        Assert.Equal(150, target.Minutes);
    }
}
