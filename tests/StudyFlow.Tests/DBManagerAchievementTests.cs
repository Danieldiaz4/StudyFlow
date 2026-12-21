using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DBManagerAchievementTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task InitializeAsync_V7Database_MigratesToV8AndKeepsSessionsGoalsAndReminder()
    {
        var topic = new StudyTopic { Name = "C#" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "async/await" };
        var start = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        using (var legacy = new SQLiteConnection(new SQLiteConnectionString(_database.FilePath,
                   SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true)))
        {
            legacy.CreateTables(CreateFlags.None, typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession),
                typeof(ActiveStudySession), typeof(WeeklyGoal), typeof(WeeklyGoalHistory), typeof(StudyReminder));
            legacy.Insert(topic);
            legacy.Insert(goal);
            legacy.Insert(new StudySession { GoalId = goal.Id, StartedAtUtc = start, DurationSeconds = 75, Notes = "conservada" });
            legacy.Insert(new StudyReminder { MinuteOfDay = 480, Days = ReminderDays.Weekdays, IsEnabled = true });
            legacy.Execute("PRAGMA user_version = 7");
        }

        var migrated = new DBManager(_database.FilePath);
        try
        {
            Assert.Equal(DBManager.SchemaVersion, await migrated.GetSchemaVersionAsync());
            Assert.Equal("async/await", Assert.Single(await migrated.GetGoalsAsync()).Title);
            var session = Assert.Single(await migrated.GetSessionsForGoalAsync(goal.Id));
            Assert.Equal(75, session.DurationSeconds);
            Assert.Equal("conservada", session.Notes);
            Assert.Single(await migrated.GetRemindersAsync());
            Assert.Equal(1, (await migrated.GetLocalProfileAsync()).Id);
            var state = await migrated.GetAchievementEvaluationStateAsync();
            Assert.Equal(-1, state.ProcessedRevision);
            // Hay una sesión de 75 s: el catálogo no está incorporado y sus logros se reconocerán como históricos.
            Assert.Equal(0, state.CatalogVersion);
        }
        finally { await migrated.CloseAsync(); }
    }

    [Fact]
    public async Task GetAchievementSnapshotAsync_ProjectsSessionTopicAndGoalHistoryWithoutNotes()
    {
        var topic = new StudyTopic { Name = "SQL" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "JOIN" };
        await _database.Db.SaveGoalAsync(goal, topic);
        var start = new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = start, DurationSeconds = 70, Notes = "no proyectar" });

        var snapshot = await _database.Db.GetAchievementSnapshotAsync();

        Assert.Single(snapshot.Sessions);
        Assert.Equal(start, snapshot.Sessions[0].StartedAtUtc);
        Assert.Equal(70, snapshot.Sessions[0].DurationSeconds);
        Assert.Equal(topic.Id, snapshot.Sessions[0].TopicId);
        Assert.Contains(topic.Id, snapshot.TopicIds);
        Assert.NotNull(snapshot.Goals);
        Assert.True(snapshot.Revision > 0);
    }

    [Fact]
    public async Task SaveFeaturedAchievementsAsync_InvalidList_RollsBackAndRetainsPreviousSelection()
    {
        var firstTwo = AchievementCatalog.All.Take(2).Select(item => item.Id).ToArray();
        await _database.Db.CommitAchievementEvaluationAsync(0, _database.Db.DataGeneration,
            firstTwo.Select(id => new AchievementUnlock { AchievementId = id, RecognizedAtUtc = DateTime.UtcNow }).ToArray());
        await _database.Db.SaveFeaturedAchievementsAsync(firstTwo);
        var previous = (await _database.Db.GetFeaturedAchievementsAsync()).Select(item => item.AchievementId).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() => _database.Db.SaveFeaturedAchievementsAsync([firstTwo[0], "unknown"]));
        await Assert.ThrowsAsync<ArgumentException>(() => _database.Db.SaveFeaturedAchievementsAsync([firstTwo[0], firstTwo[0]]));
        await Assert.ThrowsAsync<ArgumentException>(() => _database.Db.SaveFeaturedAchievementsAsync(AchievementCatalog.All.Take(4).Select(x => x.Id).ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => _database.Db.SaveFeaturedAchievementsAsync([AchievementCatalog.All[2].Id]));

        Assert.Equal(previous, (await _database.Db.GetFeaturedAchievementsAsync()).Select(item => item.AchievementId));
    }

    [Fact]
    public async Task CommitAchievementEvaluationAsync_RevisionMatchCommitsOnceAndStaleRevisionDoesNotWrite()
    {
        var snapshot = await _database.Db.GetAchievementSnapshotAsync();
        var candidate = new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = DateTime.UtcNow };

        Assert.True(await _database.Db.CommitAchievementEvaluationAsync(snapshot.Revision, snapshot.Generation, [candidate]));
        Assert.True(await _database.Db.CommitAchievementEvaluationAsync(snapshot.Revision, snapshot.Generation, [candidate]));
        Assert.Single(await _database.Db.GetAchievementUnlocksAsync());

        await _database.Db.SaveSessionAsync(new StudySession { GoalId = "x", StartedAtUtc = DateTime.UtcNow, DurationSeconds = 1 });
        Assert.False(await _database.Db.CommitAchievementEvaluationAsync(snapshot.Revision, snapshot.Generation,
            [new AchievementUnlock { AchievementId = "sessions-10", RecognizedAtUtc = DateTime.UtcNow }]));
        Assert.Single(await _database.Db.GetAchievementUnlocksAsync());
    }

    [Fact]
    public async Task ClaimAchievementCelebrationsAsync_ConcurrentClaimsAreExclusiveAndHistoricalUnlocksAreQuiet()
    {
        await _database.Db.CommitAchievementEvaluationAsync(0, _database.Db.DataGeneration,
        [
            new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = DateTime.UtcNow },
            new AchievementUnlock { AchievementId = "sessions-10", RecognizedAtUtc = DateTime.UtcNow, IsHistorical = true }
        ]);

        var batches = await Task.WhenAll(_database.Db.ClaimAchievementCelebrationsAsync(), _database.Db.ClaimAchievementCelebrationsAsync());

        Assert.Equal(1, batches.Sum(batch => batch.AchievementIds.Count));
        Assert.Contains(batches, batch => batch.AchievementIds.SequenceEqual(["first-session"]));
        Assert.All(await _database.Db.GetAchievementUnlocksAsync(), item => Assert.True(item.CelebrationConsumed));
        Assert.Empty((await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
    }

    [Fact]
    public async Task ClaimAchievementCelebrationsAsync_ActiveSessionDefersBatchWithoutConsuming()
    {
        await _database.Db.CommitAchievementEvaluationAsync(0, _database.Db.DataGeneration,
            [new AchievementUnlock { AchievementId = "first-session", RecognizedAtUtc = DateTime.UtcNow }]);
        await _database.Db.SaveActiveSessionAsync(new ActiveStudySession { GoalId = "goal" });

        Assert.Empty((await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
        Assert.False(Assert.Single(await _database.Db.GetAchievementUnlocksAsync()).CelebrationConsumed);

        await _database.Db.DeleteActiveSessionAsync();
        Assert.Equal(["first-session"], (await _database.Db.ClaimAchievementCelebrationsAsync()).AchievementIds);
    }
}
