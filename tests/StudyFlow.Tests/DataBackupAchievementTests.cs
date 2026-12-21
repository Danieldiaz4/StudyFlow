using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Restaurar una copia deja los logros al día: la caché anterior no sirve y la revisión pendiente de la copia se evalúa.</summary>
public sealed class DataBackupAchievementTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));
    private readonly FakeFilePicker _picker = new();
    private readonly FakeFileSystem _fileSystem;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly AchievementService _achievements;
    private readonly DataBackupService _service;

    public DataBackupAchievementTests()
    {
        Directory.CreateDirectory(_directory);
        _fileSystem = new FakeFileSystem(_directory);
        _achievements = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        var session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(),
            NullLogger<StudySessionService>.Instance, _achievements);
        var reminders = new StudyReminderService(new FakeReminderPlatform(), _database.Db, new FakePreferences(), _time,
            NullLogger<StudyReminderService>.Instance);
        _service = new DataBackupService(_database.Db, new FakeFileExportPlatform(), _picker, _fileSystem, _time, reminders,
            session, NullLogger<DataBackupService>.Instance, _achievements)
        {
            OpenPickedFileAsync = file => Task.FromResult<Stream>(File.OpenRead(file.FullPath))
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* Carpeta temporal. */ }
    }

    private static AchievementProgress Item(AchievementEvaluation evaluation, string id) =>
        Assert.Single(evaluation.Progress, p => p.Definition.Id == id);

    /// <summary>Copia de otra instalación con una sesión de 1 min que no se ha evaluado: su revisión queda pendiente.</summary>
    private async Task<string> CreateBackupWithUnevaluatedSessionAsync()
    {
        await using var other = new TestDatabase();
        await other.Db.SaveSessionAsync(new StudySession
        {
            GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-1), DurationSeconds = 60
        });
        var path = Path.Combine(_directory, "pending.db3");
        await other.Db.BackupToAsync(path);
        return path;
    }

    [Fact]
    public async Task RestoreAsync_BackupWithPendingRevision_ReevaluatesAndDropsCachedEvaluation()
    {
        // Este dispositivo ya tiene una evaluación en caché, sin sesiones.
        var before = await _achievements.EvaluateAsync();
        Assert.Equal(0, Item(before, "first-session").Current);
        var backup = await CreateBackupWithUnevaluatedSessionAsync();
        _picker.Result = new FileResult(backup);
        var picked = await _service.PickBackupAsync(Ct);
        Assert.NotNull(picked);

        await _service.RestoreAsync(picked, Ct);

        // La restauración evalúa la revisión de la copia: no queda pendiente.
        var state = await _database.Db.GetAchievementEvaluationStateAsync();
        Assert.Equal(state.DataRevision, state.ProcessedRevision);
        // La evaluación siguiente es nueva y ya ve la sesión restaurada.
        var after = await _achievements.EvaluateAsync();
        Assert.NotSame(before, after);
        Assert.Equal(1, Item(after, "first-session").Current);
        Assert.NotNull(Item(after, "first-session").Unlock);
        // Logro nuevo de la copia (catálogo ya incorporado en ambos lados): se celebra una vez.
        Assert.Equal(["first-session"], (await _achievements.ClaimCelebrationsAsync()).AchievementIds);
        Assert.Empty((await _achievements.ClaimCelebrationsAsync()).AchievementIds);
    }
}
