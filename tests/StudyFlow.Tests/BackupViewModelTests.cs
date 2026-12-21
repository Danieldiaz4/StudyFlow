using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class BackupViewModelTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 18, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeShare _share = new();
    private readonly FakeFilePicker _picker = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeFileSystem _fileSystem;
    private readonly StudySessionService _session;
    private readonly StudyReminderService _reminders;
    private readonly DataBackupService _service;

    public BackupViewModelTests()
    {
        Directory.CreateDirectory(_directory);
        _fileSystem = new FakeFileSystem(_directory);
        _session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        _reminders = new StudyReminderService(new FakeReminderPlatform(), _database.Db, new FakePreferences(), _time,
            NullLogger<StudyReminderService>.Instance);
        // Por defecto, como en Android e iOS: menú de compartir.
        _service = CreateService(new ShareFileExportService(_share));
    }

    private DataBackupService CreateService(IFileExportPlatformService exporter) =>
        new(_database.Db, exporter, _picker, _fileSystem, _time, _reminders, _session, NullLogger<DataBackupService>.Instance)
        {
            OpenPickedFileAsync = file => Task.FromResult<Stream>(File.OpenRead(file.FullPath))
        };

    /// <summary>Como en Windows: «Guardar como» o selector de carpeta, con el resultado que fije el test.</summary>
    private BackupViewModel CreateWithExporter(FileDeliveryResult result) =>
        new(CreateService(new FakeFileExportPlatform { Result = result }), _dialogs, NullLogger<BackupViewModel>.Instance);

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* El sistema puede retener el archivo unos instantes; es una carpeta temporal. */ }
    }

    private BackupViewModel Create(IDialogService? dialogs = null) =>
        new(_service, dialogs ?? _dialogs, NullLogger<BackupViewModel>.Instance);

    private string RestoreFolder => Path.Combine(_fileSystem.CacheDirectory, DataBackupService.RestoreFolder);

    private static async Task<StudyGoal> SaveGoalAsync(DBManager db, string title)
    {
        var topic = new StudyTopic { Name = "Tema de " + title };
        var goal = new StudyGoal { TopicId = topic.Id, Title = title, EstimatedMinutes = 30 };
        await db.SaveGoalAsync(goal, topic);
        return goal;
    }

    /// <summary>Copia de otra instalación con 1 tema, 1 objetivo («Copiado») y 1 sesión, elegida en el selector.</summary>
    private async Task<string> PickBackupFileAsync()
    {
        var other = new TestDatabase();
        try
        {
            var goal = await SaveGoalAsync(other.Db, "Copiado");
            await other.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 600 });
            var path = Path.Combine(_directory, "studyflow-copia-2026-10-18-1000.db3");
            await other.Db.BackupToAsync(path);
            _picker.Result = new FileResult(path);
            return path;
        }
        finally { await other.DisposeAsync(); }
    }

    private async Task<IReadOnlyList<string>> GoalTitlesAsync() => [.. (await _database.Db.GetGoalsAsync()).Select(g => g.Title)];

    private bool RestoreFolderIsEmpty() => !Directory.Exists(RestoreFolder) || !Directory.EnumerateFiles(RestoreFolder).Any();

    // ---- Exportar ----

    [Fact]
    public async Task ExportCommand_WithData_SharesBothCsvFilesWithoutAlert()
    {
        await SaveGoalAsync(_database.Db, "LINQ");
        var viewModel = Create();

        await viewModel.ExportCommand.ExecuteAsync();

        Assert.Equal(2, Assert.Single(_share.MultipleFilesRequests).Files!.Count);
        Assert.Empty(_dialogs.Alerts);
        Assert.False(viewModel.HasError);
    }

    // ---- Copia de seguridad ----

    [Fact]
    public async Task BackupCommand_Executed_SharesBackupFile()
    {
        await SaveGoalAsync(_database.Db, "LINQ");
        var viewModel = Create();

        await viewModel.BackupCommand.ExecuteAsync();

        var request = Assert.Single(_share.FileRequests);
        Assert.EndsWith(".db3", request.File!.FullPath);
        Assert.Empty(_dialogs.Alerts);
    }

    // ---- Restaurar ----

    [Fact]
    public async Task RestoreCommand_ConfirmationCancelled_DiscardsTemporaryCopyAndKeepsData()
    {
        await SaveGoalAsync(_database.Db, "Actual");
        await PickBackupFileAsync();
        _dialogs.ConfirmResult = false;
        var viewModel = Create();

        await viewModel.RestoreCommand.ExecuteAsync();

        Assert.Single(_dialogs.Confirmations);
        Assert.Empty(_dialogs.Alerts);
        Assert.True(RestoreFolderIsEmpty());
        Assert.Equal(["Actual"], await GoalTitlesAsync());
    }

    [Fact]
    public async Task RestoreCommand_Confirmed_RestoresDataAndShowsRestoredAlert()
    {
        await SaveGoalAsync(_database.Db, "Actual");
        var path = await PickBackupFileAsync();
        var generation = _database.Db.DataGeneration;
        var viewModel = Create();

        await viewModel.RestoreCommand.ExecuteAsync();

        var (title, message, accept) = Assert.Single(_dialogs.Confirmations);
        Assert.Equal(BackupViewModel.ConfirmRestoreTitle, title);
        Assert.Equal(BackupViewModel.ConfirmRestoreAccept, accept);
        Assert.Equal(
            $"La copia «{Path.GetFileName(path)}» tiene 1 tema, 1 objetivo y 1 sesión. Tus datos actuales se sustituirán y no se podrán recuperar.",
            message);
        Assert.Equal((BackupViewModel.RestoredTitle, BackupViewModel.RestoredMessage), Assert.Single(_dialogs.Alerts));
        Assert.Equal(["Copiado"], await GoalTitlesAsync());
        Assert.Equal(generation + 1, _database.Db.DataGeneration);
        Assert.True(RestoreFolderIsEmpty());
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task InitializeAsync_SessionStarted_DisablesRestoreAndShowsHint()
    {
        var goal = await SaveGoalAsync(_database.Db, "LINQ");
        _session.SelectGoal(goal);
        await _session.StartAsync();
        var viewModel = Create();

        await viewModel.InitializeAsync();

        Assert.False(viewModel.CanRestore);
        Assert.True(viewModel.ShowRestoreHint);
        Assert.False(viewModel.RestoreCommand.CanExecute(null));
        Assert.True(viewModel.ExportCommand.CanExecute(null));
        Assert.True(viewModel.BackupCommand.CanExecute(null));
    }
}
