using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Logros propios: cálculo desde su creación, límite, edición, aviso sin compartir, copias y migración.</summary>
public sealed class CustomAchievementTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly RecordingSharingSignals _signals = new();
    private readonly AchievementService _service;
    private readonly StudyTopic _maths = new() { Name = "Matemáticas" };
    private readonly StudyGoal _goal;

    public CustomAchievementTests()
    {
        _service = new(_database.Db, _time, new AchievementEvaluator(), _signals);
        _goal = new() { Title = "Integrales", TopicId = _maths.Id };
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private static CustomAchievement New(string name, CustomAchievementFamily family, int target, string? topicId = null) =>
        new() { Name = name, Family = family, Target = target, TopicId = topicId, CreatedAtUtc = Now.UtcDateTime };

    private Task AddSessionAsync(DateTimeOffset start, int seconds = 3600, string? goalId = null) => _database.Db.SaveSessionAsync(
        new StudySession { GoalId = goalId ?? _goal.Id, StartedAtUtc = start.UtcDateTime, DurationSeconds = seconds });

    private async Task<CustomAchievementProgress> ProgressAsync(string id) =>
        Assert.Single((await _service.EvaluateAsync()).Custom, c => c.Achievement.Id == id);

    private CustomAchievementViewModel NewForm(string? id = null)
    {
        var form = new CustomAchievementViewModel(_database.Db, new FakeNavigationService(), new FakeAccessibilityAnnouncer(), _time,
            NullLogger<CustomAchievementViewModel>.Instance);
        if (id is not null) form.ApplyQueryAttributes(new Dictionary<string, object> { [CustomAchievementViewModel.IdParameter] = id });
        return form;
    }

    [Theory]
    [InlineData(CustomAchievementFamily.Hours, false, 5 * 3600)]
    [InlineData(CustomAchievementFamily.Hours, true, 4 * 3600)]
    [InlineData(CustomAchievementFamily.Sessions, false, 5)]
    [InlineData(CustomAchievementFamily.Days, false, 4)]
    [InlineData(CustomAchievementFamily.Streak, true, 2)]
    public async Task EvaluateAsync_SessionsAroundCreation_CountsOnlyLaterOnesOfTheTopic(CustomAchievementFamily family, bool withTopic, int expected)
    {
        await _database.Db.SaveGoalAsync(_goal, _maths);
        var custom = New("Selectividad", family, 40, withTopic ? _maths.Id : null);
        await _database.Db.CreateCustomAchievementAsync(custom);
        // La misma mañana, un instante antes de crearlo: no cuenta.
        await AddSessionAsync(Now.AddTicks(-1));
        await AddSessionAsync(Now);
        await AddSessionAsync(Now.AddHours(2));
        await AddSessionAsync(Now.AddDays(1));
        await AddSessionAsync(Now.AddDays(2), goalId: "de otro tema");
        await AddSessionAsync(Now.AddDays(4));
        _time.Advance(TimeSpan.FromDays(5));

        Assert.Equal(expected, (await ProgressAsync(custom.Id)).Current);
    }

    [Fact]
    public async Task SaveCommand_TenPending_ExplainsTheLimitAndUnlockedOnesDoNotCount()
    {
        for (var i = 0; i < CustomAchievement.MaxPending; i++)
            Assert.Equal(CustomAchievementSaveResult.Saved,
                await _database.Db.CreateCustomAchievementAsync(New($"Logro {i}", CustomAchievementFamily.Sessions, i + 1)));
        var form = NewForm();
        await form.InitializeAsync();
        form.Name = "  Uno   más ";
        form.TargetText = "40";

        await form.SaveCommand.ExecuteAsync();
        Assert.Equal(CustomAchievementViewModel.LimitMessage, form.ErrorMessage);
        Assert.Equal(10, (await _service.EvaluateAsync()).Custom.Count);

        // Al conseguir el primero queda un sitio.
        await AddSessionAsync(Now);
        await _service.EvaluateAsync();
        await form.SaveCommand.ExecuteAsync();
        Assert.False(form.HasError);
        Assert.Contains((await _service.EvaluateAsync()).Custom, c => c.Achievement is { Name: "Uno más", Target: 40 });
    }

    [Fact]
    public async Task UpdateAndUnlock_PendingKeepsCreation_UnlockedIsNotEditedNorLost()
    {
        var custom = New("Repaso", CustomAchievementFamily.Hours, 40);
        await _database.Db.CreateCustomAchievementAsync(custom);
        _time.Advance(TimeSpan.FromDays(1));
        var form = NewForm(custom.Id);
        await form.InitializeAsync();
        Assert.Contains("30 de diciembre de 2026", form.CountingNote);
        // Sin elegir icono se usa el de lo que cuenta; el elegido se guarda.
        Assert.Equal(AchievementSymbol.Hours, Assert.Single(form.Icons, i => i.IsSelected).Symbol);
        form.Icons.Single(i => i.Symbol == AchievementSymbol.Flask).SelectCommand.Execute(form.Icons.Single(i => i.Symbol == AchievementSymbol.Flask));
        form.TargetText = "1";
        await form.SaveCommand.ExecuteAsync();
        Assert.Equal(AchievementSymbol.Flask, (await ProgressAsync(custom.Id)).Achievement.Symbol);
        Assert.Equal(Now.UtcDateTime, (await ProgressAsync(custom.Id)).Achievement.CreatedAtUtc);

        await AddSessionAsync(Now);
        Assert.True((await ProgressAsync(custom.Id)).Achievement.IsUnlocked);
        custom.Target = 2;
        Assert.Equal(CustomAchievementSaveResult.AlreadyUnlocked, await _database.Db.UpdateCustomAchievementAsync(custom));
        _database.ExecuteRaw("DELETE FROM StudySessions");
        await _database.Db.SaveGoalAsync(_goal);

        var kept = (await ProgressAsync(custom.Id)).Achievement;
        Assert.True(kept.IsUnlocked);
        Assert.Equal(1, kept.Target);
    }

    [Fact]
    public async Task ClaimCelebrations_CustomAndCatalogTogether_CelebratesBothAndSharesOnlyTheCatalogOne()
    {
        await _service.EvaluateAsync();
        var custom = New("Selectividad", CustomAchievementFamily.Sessions, 1);
        await _database.Db.CreateCustomAchievementAsync(custom);
        await AddSessionAsync(Now);
        var inbox = new CelebrationInbox(_service);

        await inbox.ClaimAsync();
        // Borrado antes de enseñarse: el aviso sigue teniendo su nombre.
        await _service.DeleteCustomAsync(custom.Id);
        var batch = inbox.TakePending()!;

        Assert.Equal("Has desbloqueado 2 logros: Selectividad y Primera sesión.", AchievementCelebration.Announcement(batch));
        Assert.Equal([true, false], AchievementCelebration.Badges(batch).Select(b => b.IsCustom));
        Assert.Equal(["first-session"], Assert.Single(_signals.Unlocks));
        Assert.Equal(["first-session"], (await _database.Db.GetAchievementUnlocksAsync()).Select(u => u.AchievementId));
        Assert.Equal(0, (await _service.ClaimCelebrationsAsync()).Count);
        Assert.Empty((await _service.EvaluateAsync()).Custom);
    }

    [Fact]
    public async Task MigrationFromV13_AndRestoringBackups_KeepDataAndDropImpossibleRows()
    {
        await _database.Db.SaveGoalAsync(_goal, _maths);
        await AddSessionAsync(Now.AddDays(-1));
        _database.ExecuteRaw("DROP TABLE CustomAchievement");
        _database.ExecuteRaw("PRAGMA user_version = 13");
        var oldBackup = _database.FilePath + ".v13";
        File.Copy(_database.FilePath, oldBackup);
        // Comparte la conexión del archivo con _database: la cierra el propio TestDatabase.
        var migrated = new DBManager(_database.FilePath);
        Assert.Equal(DBManager.SchemaVersion, await migrated.GetSchemaVersionAsync());
        Assert.Single(await migrated.GetSessionsForGoalAsync(_goal.Id));

        var done = New("Hecho", CustomAchievementFamily.Sessions, 1);
        var pending = New("Pendiente", CustomAchievementFamily.Hours, 40, "tema borrado");
        pending.Icon = AchievementSymbol.Music;
        await _database.Db.CreateCustomAchievementAsync(done);
        await _database.Db.CreateCustomAchievementAsync(pending);
        await AddSessionAsync(Now);
        await _service.ClaimCelebrationsAsync();
        // Filas que la app no escribe: cifra, familia, nombre y fecha imposibles.
        foreach (var (name, family, target, created) in new[]
        {
            ("Cifra", 1, 5001, 1L), ("Familia", 9, 5, 1L), ("  ", 1, 5, 1L), (new string('a', 41), 1, 5, 1L), ("Fecha", 1, 5, long.MaxValue)
        })
            _database.ExecuteRaw("INSERT INTO CustomAchievement (Id, Name, Family, Target, CreatedAtUtc) VALUES (?, ?, ?, ?, ?)",
                Guid.NewGuid().ToString(), name, family, target, created);
        var backup = _database.FilePath + ".v14";
        await _database.Db.BackupToAsync(backup);

        await _database.Db.RestoreFromAsync(oldBackup);
        Assert.Empty((await _service.EvaluateAsync()).Custom);
        await _database.Db.RestoreFromAsync(backup);

        var restored = (await _service.EvaluateAsync()).Custom;
        Assert.Equal([done.Id, pending.Id], restored.Select(c => c.Achievement.Id).OrderBy(id => id == pending.Id));
        Assert.True((await ProgressAsync(done.Id)).Achievement.IsUnlocked);
        Assert.Equal(Now.UtcDateTime, (await ProgressAsync(pending.Id)).Achievement.CreatedAtUtc);
        Assert.Null((await ProgressAsync(pending.Id)).TopicName);
        Assert.Equal(AchievementSymbol.Music, (await ProgressAsync(pending.Id)).Achievement.Symbol);
        Assert.Equal(0, (await _service.ClaimCelebrationsAsync()).Count);
    }
}
