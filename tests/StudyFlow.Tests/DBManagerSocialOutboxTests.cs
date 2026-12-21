using SQLite;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DBManagerSocialOutboxTests : IAsyncDisposable
{
    private const string AccountA = "cuenta-a";
    private const string AccountB = "cuenta-b";
    private static readonly DateTime T0 = new(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);

    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));

    public DBManagerSocialOutboxTests() => Directory.CreateDirectory(_directory);

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* El sistema puede retener el archivo unos instantes; es una carpeta temporal. */ }
    }

    private string TempFile(string name) => Path.Combine(_directory, name);

    private static SQLiteConnection Open(string path) =>
        new(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create, storeDateTimeAsTicks: true));

    private static SocialOutboxEntry PublishEntry(string postId, string accountId = AccountA, DateTime? enqueuedAtUtc = null) => new()
    {
        PostId = postId,
        AccountId = accountId,
        Operation = SocialOutboxOperation.Publish,
        Kind = SocialPostKind.Achievement,
        AchievementId = "first-session",
        OccurredAtUtc = T0,
        EnqueuedAtUtc = enqueuedAtUtc ?? T0,
    };

    private static SocialOutboxEntry RetractEntry(string postId, string accountId = AccountA, DateTime? enqueuedAtUtc = null) => new()
    {
        PostId = postId,
        AccountId = accountId,
        Operation = SocialOutboxOperation.Retract,
        Kind = SocialPostKind.WeeklyGoal,
        WeekStart = "2026-11-09",
        GoalMinutes = 120,
        OccurredAtUtc = T0,
        EnqueuedAtUtc = enqueuedAtUtc ?? T0,
    };

    // Tablas de la versión 8 (todo lo anterior a la cola social).
    private static void CreateV8Tables(SQLiteConnection connection) => connection.CreateTables(CreateFlags.None,
        typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession), typeof(ActiveStudySession), typeof(WeeklyGoal),
        typeof(WeeklyGoalHistory), typeof(StudyReminder), typeof(AchievementUnlock), typeof(LocalProfile),
        typeof(FeaturedAchievement), typeof(AchievementEvaluationState));

    // Copia creada a mano con la versión indicada; las tablas las decide cada test.
    private string CreateRawBackup(string name, int version, Action<SQLiteConnection> build)
    {
        var path = TempFile(name);
        using (var connection = Open(path))
        {
            build(connection);
            connection.Execute($"PRAGMA user_version = {version}");
        }
        return path;
    }

    private static async Task<List<string>> PostIdsAsync(DBManager db, string accountId) =>
        (await db.GetSocialOutboxAsync(accountId)).Select(e => e.PostId).ToList();

    [Fact]
    public async Task InitializeAsync_V8Database_MigratesToV9KeepsDataAndQueueWorks()
    {
        var topic = new StudyTopic { Name = "C#" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "LINQ" };
        using (var legacy = Open(_database.FilePath))
        {
            CreateV8Tables(legacy);
            legacy.Insert(topic);
            legacy.Insert(goal);
            legacy.Insert(new StudySession { GoalId = goal.Id, StartedAtUtc = T0, DurationSeconds = 120, Notes = "conservada" });
            legacy.Execute("PRAGMA user_version = 8");
        }

        var db = _database.Db;
        Assert.Equal(DBManager.SchemaVersion, await db.GetSchemaVersionAsync());
        Assert.Equal("LINQ", Assert.Single(await db.GetGoalsAsync()).Title);
        var session = Assert.Single(await db.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal(120, session.DurationSeconds);
        Assert.Equal("conservada", session.Notes);

        await db.EnqueueSocialAsync(PublishEntry("post-1"));
        Assert.Equal(["post-1"], await PostIdsAsync(db, AccountA));
    }

    [Fact]
    public async Task EnqueueSocialAsync_PublishFailedThenRetractSamePost_LeavesRetractAtEndWithoutAttempts()
    {
        var db = _database.Db;
        await db.EnqueueSocialAsync(PublishEntry("p1", enqueuedAtUtc: T0));
        await db.EnqueueSocialAsync(PublishEntry("p2", enqueuedAtUtc: T0.AddMinutes(1)));
        await db.MarkSocialOutboxFailedAsync("p1", "red caída");
        await db.MarkSocialOutboxFailedAsync("p1", "otra vez");

        await db.EnqueueSocialAsync(RetractEntry("p1", enqueuedAtUtc: T0.AddMinutes(2)));

        var queue = await db.GetSocialOutboxAsync(AccountA);
        Assert.Equal(["p2", "p1"], queue.Select(e => e.PostId));
        var retract = queue[1];
        Assert.Equal(SocialOutboxOperation.Retract, retract.Operation);
        Assert.Equal(SocialPostKind.WeeklyGoal, retract.Kind);
        Assert.Equal(0, retract.Attempts);
        Assert.Null(retract.LastError);
    }

    [Fact]
    public async Task GetSocialOutboxAsync_SameEnqueueTime_OrdersByInsertionOrder()
    {
        var db = _database.Db;
        await db.EnqueueSocialAsync(PublishEntry("x", enqueuedAtUtc: T0));
        await db.EnqueueSocialAsync(PublishEntry("y", enqueuedAtUtc: T0));
        await db.EnqueueSocialAsync(PublishEntry("z", enqueuedAtUtc: T0));
        await db.EnqueueSocialAsync(PublishEntry("previa", enqueuedAtUtc: T0.AddMinutes(-1)));

        Assert.Equal(["previa", "x", "y", "z"], await PostIdsAsync(db, AccountA));
    }

    [Fact]
    public async Task GetSocialOutboxAsync_SeveralAccounts_ReturnsOnlyThatAccount()
    {
        var db = _database.Db;
        await db.EnqueueSocialAsync(PublishEntry("a1", AccountA));
        await db.EnqueueSocialAsync(PublishEntry("b1", AccountB));
        await db.EnqueueSocialAsync(RetractEntry("a2", AccountA, enqueuedAtUtc: T0.AddMinutes(1)));

        Assert.Equal(["a1", "a2"], await PostIdsAsync(db, AccountA));
        Assert.Equal(["b1"], await PostIdsAsync(db, AccountB));
        Assert.Empty(await db.GetSocialOutboxAsync("cuenta-sin-cola"));
    }

    [Fact]
    public async Task EnqueueSocialAsync_UtcDates_ReadBackAsUtcWithSameTicks()
    {
        var db = _database.Db;
        var occurred = new DateTime(2026, 11, 9, 18, 30, 15, 123, DateTimeKind.Utc);
        var enqueued = new DateTime(2026, 11, 9, 18, 31, 0, 456, DateTimeKind.Utc);
        await db.EnqueueSocialAsync(new SocialOutboxEntry
        {
            PostId = "utc",
            AccountId = AccountA,
            Operation = SocialOutboxOperation.Publish,
            Kind = SocialPostKind.Achievement,
            AchievementId = "first-session",
            OccurredAtUtc = occurred,
            EnqueuedAtUtc = enqueued,
        });

        var entry = Assert.Single(await db.GetSocialOutboxAsync(AccountA));

        Assert.Equal(DateTimeKind.Utc, entry.OccurredAtUtc.Kind);
        Assert.Equal(occurred.Ticks, entry.OccurredAtUtc.Ticks);
        Assert.Equal(DateTimeKind.Utc, entry.EnqueuedAtUtc.Kind);
        Assert.Equal(enqueued.Ticks, entry.EnqueuedAtUtc.Ticks);
    }

    [Fact]
    public async Task BackupToAsync_QueueWithRows_CopyHasEmptyTableAndLiveQueueUnchanged()
    {
        var db = _database.Db;
        await db.EnqueueSocialAsync(PublishEntry("p1"));
        await db.EnqueueSocialAsync(RetractEntry("p2", enqueuedAtUtc: T0.AddMinutes(1)));
        var destination = TempFile("copia.db3");

        await db.BackupToAsync(destination);

        using (var copy = Open(destination))
            Assert.Equal(0, copy.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(SocialOutboxEntry)}"));
        Assert.Equal(["p1", "p2"], await PostIdsAsync(db, AccountA));
    }

    [Fact]
    public async Task RestoreFromAsync_V9BackupWithQueueRows_QueueEmptyAfterRestoreEvenIfLiveHadRows()
    {
        var backup = CreateRawBackup("v9-con-cola.db3", 9, connection =>
        {
            connection.CreateTables<StudyTopic, StudyGoal, StudySession>();
            connection.CreateTable<SocialOutboxEntry>();
            connection.Insert(new StudyGoal { Title = "de la copia" });
            connection.Insert(PublishEntry("copia-1"));
            connection.Insert(RetractEntry("copia-2", enqueuedAtUtc: T0.AddMinutes(1)));
        });
        var db = _database.Db;
        await db.EnqueueSocialAsync(PublishEntry("viva-a"));
        await db.EnqueueSocialAsync(PublishEntry("viva-b", AccountB));

        await db.RestoreFromAsync(backup);

        Assert.Empty(await db.GetSocialOutboxAsync(AccountA));
        Assert.Empty(await db.GetSocialOutboxAsync(AccountB));
        Assert.Equal("de la copia", Assert.Single(await db.GetGoalsAsync()).Title);
    }
}
