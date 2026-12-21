using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SQLite;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class DataBackupServiceTests : IAsyncDisposable
{
    // 23:30 UTC del domingo 18 = 01:30 del lunes 19 en UTC+2: cambia la fecha local.
    private static readonly DateTimeOffset Now = new(2026, 10, 18, 23, 30, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Plus2 = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");

    private readonly TestDatabase _database = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));
    private readonly FakeShare _share = new();
    private readonly FakeFilePicker _picker = new();
    private readonly FakeFileSystem _fileSystem;
    private readonly FakeReminderPlatform _reminderPlatform = new();
    private readonly StudySessionService _session;
    private readonly StudyReminderService _reminders;
    private readonly ZonedTimeProvider _time = new(Now, Plus2);
    private readonly DataBackupService _service;

    public DataBackupServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _fileSystem = new FakeFileSystem(_directory);
        _session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        _reminders = new StudyReminderService(_reminderPlatform, _database.Db, new FakePreferences(), _time,
            NullLogger<StudyReminderService>.Instance);
        _service = CreateService();
    }

    private DataBackupService CreateService(Func<FileResult, Task<Stream>>? open = null, long maxBytes = DataBackupService.DefaultMaxBackupBytes,
        IFileExportPlatformService? exporter = null) =>
        new(_database.Db, exporter ?? new ShareFileExportService(_share), _picker, _fileSystem, _time, _reminders, _session, NullLogger<DataBackupService>.Instance)
        {
            OpenPickedFileAsync = open ?? (file => Task.FromResult<Stream>(File.OpenRead(file.FullPath))),
            MaxBackupBytes = maxBytes
        };

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* El sistema puede retener el archivo unos instantes; es una carpeta temporal. */ }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string CacheFolder(string name) => Path.Combine(_fileSystem.CacheDirectory, name);

    private static async Task<StudyGoal> SaveGoalAsync(DBManager db, string topicName, string title)
    {
        var topic = new StudyTopic { Name = topicName };
        var goal = new StudyGoal { TopicId = topic.Id, Title = title, EstimatedMinutes = 30 };
        await db.SaveGoalAsync(goal, topic);
        return goal;
    }

    /// <summary>Copia de otra instalación con un objetivo, una sesión y un recordatorio activo.</summary>
    private async Task<string> CreateBackupFileAsync(string title, int? userVersion = null)
    {
        var other = new TestDatabase();
        try
        {
            var goal = await SaveGoalAsync(other.Db, "Otro tema", title);
            await other.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = DateTime.UtcNow, DurationSeconds = 600 });
            await other.Db.SaveReminderAsync(new StudyReminder { MinuteOfDay = 8 * 60, Days = ReminderDays.Monday, CreatedAtUtc = DateTime.UtcNow });
            var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.db3");
            await other.Db.BackupToAsync(path);
            if (userVersion is { } version)
            {
                using var connection = new SQLiteConnection(path);
                connection.Execute($"PRAGMA user_version = {version}");
            }
            return path;
        }
        finally { await other.DisposeAsync(); }
    }

    private async Task<PickedBackup> PickAsync(string path)
    {
        _picker.Result = new FileResult(path);
        var picked = await _service.PickBackupAsync(Ct);
        Assert.NotNull(picked);
        return picked;
    }

    // ---- CSV ----

    [Fact]
    public void BuildSessionsCsv_NonUtcZone_WritesLocalDateTimeAndDurations()
    {
        var rows = new[]
        {
            new SessionExportRow
            {
                StartedAtUtc = new DateTime(2026, 10, 18, 23, 30, 0), DurationSeconds = 90,
                GoalId = "g", GoalTitle = "JOIN", TopicName = "SQL", Notes = "ok"
            }
        };

        var csv = DataBackupService.BuildSessionsCsv(rows, Plus2);

        Assert.Equal(
            "Fecha;Hora de inicio;Duración (min);Duración (s);Tema;Objetivo;Nota\r\n" +
            "2026-10-19;01:30;2;90;SQL;JOIN;ok\r\n", csv);
    }

    [Fact]
    public void BuildSessionsCsv_SeparatorQuotesAndLineBreaks_QuotesFieldsRfc4180()
    {
        var rows = new[]
        {
            new SessionExportRow
            {
                StartedAtUtc = new DateTime(2026, 1, 5, 10, 0, 0), DurationSeconds = 60, GoalId = "g",
                GoalTitle = "Tema \"difícil\"", TopicName = "A;B", Notes = "línea 1\r\nlínea 2"
            }
        };

        var csv = DataBackupService.BuildSessionsCsv(rows, TimeZoneInfo.Utc);

        Assert.EndsWith(";\"A;B\";\"Tema \"\"difícil\"\"\";\"línea 1\r\nlínea 2\"\r\n", csv);
    }

    [Theory]
    [InlineData("=SUMA(A1)", "'=SUMA(A1)")]
    [InlineData("-5 min", "'-5 min")]
    [InlineData("\tdato", "'\tdato")]
    [InlineData("Repaso = bien", "Repaso = bien")]
    public void Text_FormulaPrefixes_AddsApostrophe(string? value, string expected) =>
        Assert.Equal(expected, DataBackupService.Text(value));

    // ---- Exportación ----

    [Fact]
    public async Task ExportCsvAsync_WithData_SharesTwoUtf8BomFilesNamedWithLocalDate()
    {
        var goal = await SaveGoalAsync(_database.Db, "SQL", "JOIN");
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = Now.UtcDateTime, DurationSeconds = 120, Notes = "ñ" });

        var result = await _service.ExportCsvAsync(Ct);

        Assert.Equal(new ExportResult(ExportOutcome.Shared), result);
        var request = Assert.Single(_share.MultipleFilesRequests);
        Assert.Equal(DataBackupService.ExportShareTitle, request.Title);
        Assert.Equal(["studyflow-sesiones-2026-10-19.csv", "studyflow-objetivos-2026-10-19.csv"],
            request.Files!.Select(f => Path.GetFileName(f.FullPath)));
        Assert.All(request.Files!, f => Assert.Equal("text/csv", f.ContentType));
        var sessions = _share.SharedContents["studyflow-sesiones-2026-10-19.csv"];
        Assert.Equal([0xEF, 0xBB, 0xBF], sessions[..3]);
        Assert.Equal("2026-10-19;01:30;2;120;SQL;JOIN;ñ", Encoding.UTF8.GetString(sessions[3..]).Split("\r\n")[1]);
        var goals = Encoding.UTF8.GetString(_share.SharedContents["studyflow-objetivos-2026-10-19.csv"][3..]);
        Assert.Equal("SQL;JOIN;Media;Por empezar;30;2", goals.Split("\r\n")[1]);
    }

    [Fact]
    public async Task ExportCsvAsync_NoData_ReturnsNoDataWithoutSharing()
    {
        var result = await _service.ExportCsvAsync(Ct);

        Assert.Equal(new ExportResult(ExportOutcome.NoData), result);
        Assert.Empty(_share.MultipleFilesRequests);
    }

    // ---- Copia de seguridad ----

    [Fact]
    public async Task CreateBackupAsync_WithData_SharesValidDatabaseAndDeletesOldCopies()
    {
        await SaveGoalAsync(_database.Db, "SQL", "JOIN");
        Directory.CreateDirectory(CacheFolder(DataBackupService.BackupFolder));
        var stale = Path.Combine(CacheFolder(DataBackupService.BackupFolder), "studyflow-copia-2020-01-01-0000.db3");
        await File.WriteAllTextAsync(stale, "viejo", Ct);

        await _service.CreateBackupAsync(Ct);

        var request = Assert.Single(_share.FileRequests);
        Assert.Equal(DataBackupService.BackupShareTitle, request.Title);
        Assert.Equal("studyflow-copia-2026-10-19-0130.db3", Path.GetFileName(request.File!.FullPath));
        Assert.Equal("application/octet-stream", request.File.ContentType);
        Assert.False(File.Exists(stale));
        var info = await DBManager.InspectBackupAsync(request.File.FullPath);
        Assert.Equal(new BackupInfo(DBManager.SchemaVersion, 1, 1, 0), info);
    }

    // ---- Elegir copia ----

    [Fact]
    public async Task PickBackupAsync_ValidBackup_ReturnsInfoAndLocalCopy()
    {
        var path = await CreateBackupFileAsync("rebase");

        var picked = await PickAsync(path);

        Assert.Equal(Path.GetFileName(path), picked.FileName);
        Assert.Equal(new BackupInfo(DBManager.SchemaVersion, 1, 1, 1), picked.Info);
        Assert.True(File.Exists(picked.LocalPath));
        Assert.StartsWith(CacheFolder(DataBackupService.RestoreFolder), picked.LocalPath);
    }

    [Fact]
    public async Task PickBackupAsync_NotSqlite_ThrowsMessageAndDeletesTemporaryCopy()
    {
        var path = Path.Combine(_directory, "notas.db3");
        await File.WriteAllTextAsync(path, "esto no es una base de datos", Ct);
        _picker.Result = new FileResult(path);

        var ex = await Assert.ThrowsAsync<BackupException>(() => _service.PickBackupAsync(Ct));

        Assert.Equal("El archivo no es una copia de StudyFlow válida o está dañado.", ex.Message);
        Assert.Empty(Directory.GetFiles(CacheFolder(DataBackupService.RestoreFolder)));
    }

    // ---- Restaurar ----

    [Fact]
    public async Task RestoreAsync_SessionInProgress_ThrowsAndDeletesTemporaryCopy()
    {
        var goal = await SaveGoalAsync(_database.Db, "SQL", "JOIN");
        var picked = await PickAsync(await CreateBackupFileAsync("rebase"));
        _session.SelectGoal(goal);
        await _session.StartAsync();

        Assert.False(_service.CanRestore);
        var ex = await Assert.ThrowsAsync<BackupException>(() => _service.RestoreAsync(picked, Ct));

        Assert.Equal("Termina la sesión en curso antes de restaurar una copia.", ex.Message);
        Assert.False(File.Exists(picked.LocalPath));
        Assert.Equal("JOIN", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
    }

    [Fact]
    public async Task RestoreAsync_ValidBackup_ReplacesDataDeletesCopyAndReschedulesReminders()
    {
        var current = await SaveGoalAsync(_database.Db, "SQL", "JOIN");
        _session.SelectGoal(current);
        var picked = await PickAsync(await CreateBackupFileAsync("rebase"));

        Assert.True(_service.CanRestore);
        await _service.RestoreAsync(picked, Ct);

        Assert.Equal("rebase", Assert.Single(await _database.Db.GetGoalsAsync()).Title);
        Assert.False(File.Exists(picked.LocalPath));
        Assert.Null(_session.Goal);
        var scheduled = Assert.Single(_reminderPlatform.Scheduled);
        Assert.Equal([new ReminderOccurrence(DayOfWeek.Monday, TimeSpan.FromHours(8))], scheduled);
        Assert.Equal([false], _reminderPlatform.PermissionRequested);
    }

    [Fact]
    public async Task PickBackupAsync_UnknownLengthOverLimit_StopsCopyAndDeletesTemporaryCopy()
    {
        // Cabecera válida y 1 MB detrás: la copia se corta en el primer bloque que pasa del límite.
        var path = Path.Combine(_directory, "enorme.db3");
        await File.WriteAllBytesAsync(path, [.. "SQLite format 3\0"u8, .. new byte[1024 * 1024]], Ct);
        TrackingStream? stream = null;
        var service = CreateService(file => Task.FromResult<Stream>(stream = new TrackingStream(File.OpenRead(file.FullPath), seekable: false)), maxBytes: 4096);
        _picker.Result = new FileResult(path);

        var ex = await Assert.ThrowsAsync<BackupException>(() => service.PickBackupAsync(Ct));

        Assert.Equal(DataBackupService.TooLargeMessage, ex.Message);
        Assert.True(stream!.BytesRead < new FileInfo(path).Length);
        Assert.Empty(Directory.GetFiles(CacheFolder(DataBackupService.RestoreFolder)));
    }

    [Fact]
    public async Task CleanupTemporaryFiles_FilesFromPreviousRuns_DeletesOnlyOlderThanService()
    {
        var old = new List<string>();
        var recent = new List<string>();
        foreach (var name in new[] { DataBackupService.ExportFolder, DataBackupService.BackupFolder, DataBackupService.RestoreFolder })
        {
            var folder = Directory.CreateDirectory(CacheFolder(name)).FullName;
            var oldFile = Path.Combine(folder, "viejo.tmp");
            var newFile = Path.Combine(folder, "nuevo.tmp");
            await File.WriteAllTextAsync(oldFile, "x", Ct);
            await File.WriteAllTextAsync(newFile, "x", Ct);
            File.SetLastWriteTimeUtc(oldFile, Now.UtcDateTime.AddDays(-1));
            File.SetLastWriteTimeUtc(newFile, Now.UtcDateTime.AddMinutes(1));
            old.Add(oldFile);
            recent.Add(newFile);
        }

        _service.CleanupTemporaryFiles();

        Assert.All(old, f => Assert.False(File.Exists(f)));
        Assert.All(recent, f => Assert.True(File.Exists(f)));
    }
    /// <summary>Reloj fijo con una zona local configurable.</summary>
    private sealed class ZonedTimeProvider(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => zone;
    }

    /// <summary>Envuelve un stream, cuenta los bytes leídos y puede ocultar que admite búsqueda (como un content:// de Android).</summary>
    private sealed class TrackingStream(Stream inner, bool seekable) : Stream
    {
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => seekable;
        public override bool CanWrite => false;
        public override long Length => seekable ? inner.Length : throw new NotSupportedException();
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        private int Count(int read)
        {
            BytesRead += read;
            return read;
        }
    }
}
