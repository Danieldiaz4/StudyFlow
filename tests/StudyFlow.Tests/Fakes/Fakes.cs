global using static StudyFlow.Tests.Fakes.TestWeeks;
using SQLite;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

public sealed class FakeDialogService : IDialogService
{
    public List<(string Title, string Message)> Alerts { get; } = [];
    public bool ConfirmResult { get; set; } = true;
    public Queue<string?> PromptResults { get; } = new();

    public Task ShowAlertAsync(string title, string message, string? cancel = null)
    {
        Alerts.Add((title, message));
        return Task.CompletedTask;
    }

    public List<(string Title, string Message, string Accept)> Confirmations { get; } = [];

    /// <summary>Si no es null, <see cref="ConfirmAsync"/> devuelve esta tarea (diálogo abierto hasta completarla).</summary>
    public TaskCompletionSource<bool>? ConfirmGate { get; set; }
    /// <summary>Se completa al abrirse una confirmación: el test sabe que el diálogo está visible.</summary>
    public TaskCompletionSource ConfirmStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<bool> ConfirmAsync(string title, string message, string accept, string? cancel = null)
    {
        Confirmations.Add((title, message, accept));
        ConfirmStarted.TrySetResult();
        return ConfirmGate is { } gate ? gate.Task : Task.FromResult(ConfirmResult);
    }

    /// <summary>Cada llamada a <see cref="PromptAsync"/>: título, mensaje y valor inicial (el borrador que se muestra).</summary>
    public List<(string Title, string Message, string InitialValue)> Prompts { get; } = [];

    /// <summary>Si no es null, <see cref="PromptAsync"/> devuelve esta tarea (diálogo abierto hasta completarla).</summary>
    public TaskCompletionSource<string?>? PromptGate { get; set; }

    public Task<string?> PromptAsync(string title, string message, string initialValue, string? accept = null,
        string? cancel = null, Keyboard? keyboard = null, int maxLength = -1)
    {
        Prompts.Add((title, message, initialValue));
        if (PromptGate is { } gate) return gate.Task;
        return Task.FromResult(PromptResults.Count > 0 ? PromptResults.Dequeue() : null);
    }

    /// <summary>Cada hoja de acciones abierta: título, opción destructiva y resto de opciones.</summary>
    public List<(string Title, string? Destruction, string[] Options)> Choices { get; } = [];

    /// <summary>Respuestas de <see cref="ChooseAsync"/> en orden (null = cancelar); vacía, cancela.</summary>
    public Queue<string?> ChooseResults { get; } = new();

    /// <summary>Si no es null, <see cref="ChooseAsync"/> devuelve esta tarea (hoja abierta hasta completarla).</summary>
    public TaskCompletionSource<string?>? ChooseGate { get; set; }
    /// <summary>Se completa al abrirse una hoja de acciones.</summary>
    public TaskCompletionSource ChooseStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<string?> ChooseAsync(string title, string cancel, string? destruction, params string[] options)
    {
        Choices.Add((title, destruction, options));
        ChooseStarted.TrySetResult();
        if (ChooseGate is { } gate) return gate.Task;
        return Task.FromResult(ChooseResults.Count > 0 ? ChooseResults.Dequeue() : null);
    }
}

/// <summary>Sustituye al lector de pantalla: guarda los textos anunciados.</summary>
public sealed class FakeAccessibilityAnnouncer : IAccessibilityAnnouncer
{
    public List<string> Messages { get; } = [];

    public void Announce(string message) => Messages.Add(message);
}

public sealed class FakeNavigationService : INavigationService
{
    public List<(string Route, IDictionary<string, object>? Parameters)> Navigations { get; } = [];
    public bool CanGoBack { get; set; }
    public HashSet<string> OpenRoutes { get; } = [];

    public bool IsOpen(string route) => OpenRoutes.Contains(route);

    public Task GoToAsync(string route, IDictionary<string, object>? parameters = null)
    {
        Navigations.Add((route, parameters));
        return Task.CompletedTask;
    }
}

public sealed class FakeHapticService : IHapticService
{
    public List<HapticKind> Performed { get; } = [];

    public void Perform(HapticKind kind) => Performed.Add(kind);
}

/// <summary>Sustituye a <c>HapticFeedback.Default</c> para probar <see cref="HapticService"/>.</summary>
public sealed class FakeHapticFeedback : IHapticFeedback
{
    public bool IsSupported { get; set; } = true;
    public Exception? Error { get; set; }
    public List<HapticFeedbackType> Performed { get; } = [];

    public void Perform(HapticFeedbackType type)
    {
        if (Error is not null) throw Error;
        Performed.Add(type);
    }
}

/// <summary>
/// Reloj controlable; la zona local es UTC para que las pruebas no dependan del equipo.
/// Sus temporizadores (p. ej. <c>Task.Delay</c> con este proveedor) solo vencen al llamar a <see cref="Advance"/>.
/// </summary>
public sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now.UtcTicks;

    public void Advance(TimeSpan amount)
    {
        _now += amount;
        FakeTimer[] due;
        lock (_timers) due = [.. _timers.Where(t => t.DueAt <= _now)];
        foreach (var timer in due) timer.Fire();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    // Con periodo (el PeriodicTimer del reloj de SessionViewModel) vuelve a vencer un periodo después de dispararse:
    // cada Advance lo dispara como mucho una vez, como un único tic del reloj.
    private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._timers)
            {
                owner._timers.Remove(this);
                _period = period;
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                DueAt = owner._now + dueTime;
                owner._timers.Add(this);
            }
            return true;
        }

        public void Fire()
        {
            lock (owner._timers)
            {
                owner._timers.Remove(this);
                if (_period > TimeSpan.Zero && _period != Timeout.InfiniteTimeSpan)
                {
                    DueAt = owner._now + _period;
                    owner._timers.Add(this);
                }
            }
            callback(state);
        }

        public void Dispose() { lock (owner._timers) owner._timers.Remove(this); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

public sealed class FakePreferences : IPreferences
{
    private readonly Dictionary<string, object?> _values = [];

    public bool ContainsKey(string key, string? sharedName = null) => _values.ContainsKey(key);
    public void Remove(string key, string? sharedName = null) => _values.Remove(key);
    public void Clear(string? sharedName = null) => _values.Clear();
    public void Set<T>(string key, T value, string? sharedName = null) => _values[key] = value;
    public T Get<T>(string key, T defaultValue, string? sharedName = null) =>
        _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
}

public sealed class FakeReminderPlatform : IStudyReminderPlatformService
{
    /// <summary>Avisos de cada llamada a <see cref="ScheduleAsync"/> que terminó bien.</summary>
    public List<IReadOnlyList<ReminderOccurrence>> Scheduled { get; } = [];
    /// <summary>Valor de <c>requestPermission</c> en cada llamada a <see cref="ScheduleAsync"/> (también las que fallan).</summary>
    public List<bool> PermissionRequested { get; } = [];
    public int CancelCount { get; private set; }
    public int OnTimeRequests { get; private set; }
    /// <summary>
    /// Si no es null, <see cref="ScheduleAsync"/> lanza esta excepción después de quitar los avisos (<see cref="Pending"/>
    /// queda vacío), como las plataformas reales sin permiso.
    /// </summary>
    public Exception? ScheduleError { get; set; }
    public bool IsSupported { get; set; } = true;
    public bool CanRemindOnTime { get; set; } = true;
    public int MaxOccurrences { get; set; } = 42;
    /// <summary>Resultado de <see cref="AreNotificationsAllowedAsync"/> (no afecta a <see cref="ScheduleAsync"/>).</summary>
    public bool NotificationsAllowed { get; set; } = true;

    /// <summary>Avisos vigentes: los de la última programación, o ninguno si después se cancelaron.</summary>
    public IReadOnlyList<ReminderOccurrence> Pending { get; private set; } = [];

    public Task<bool> AreNotificationsAllowedAsync() => Task.FromResult(NotificationsAllowed);

    public Task RequestOnTimeRemindersAsync()
    {
        OnTimeRequests++;
        return Task.CompletedTask;
    }

    /// <summary>Si no es null, <see cref="ScheduleAsync"/> espera a que se complete (simula una programación lenta).</summary>
    public TaskCompletionSource? ScheduleGate { get; set; }

    public async Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission)
    {
        PermissionRequested.Add(requestPermission);
        if (ScheduleGate is { } gate) await gate.Task;
        Pending = [];
        if (ScheduleError is not null) throw ScheduleError;
        Scheduled.Add(occurrences);
        Pending = occurrences;
    }

    public Task CancelAllAsync()
    {
        CancelCount++;
        Pending = [];
        return Task.CompletedTask;
    }
}

public sealed class FakePomodoroAlertPlatform : IPomodoroAlertPlatformService
{
    /// <summary>Lista de avisos de cada llamada a <see cref="ScheduleAsync"/>.</summary>
    public List<IReadOnlyList<PomodoroAlert>> Scheduled { get; } = [];
    public int CancelCount { get; private set; }
    public int OnTimeRequests { get; private set; }
    public Exception? ScheduleError { get; set; }
    public bool IsSupported { get; set; } = true;
    public bool CanAlertOnTime { get; set; } = true;
    public int MaxAlerts { get; set; } = 16;
    /// <summary>Valor de <c>requestPermission</c> en cada llamada a <see cref="ScheduleAsync"/>.</summary>
    public List<bool> PermissionRequested { get; } = [];

    /// <summary>Avisos vigentes: los de la última programación, o ninguno si después se cancelaron.</summary>
    public IReadOnlyList<PomodoroAlert> Pending { get; private set; } = [];

    public Task RequestOnTimeAlertsAsync()
    {
        OnTimeRequests++;
        return Task.CompletedTask;
    }

    public Task ScheduleAsync(IReadOnlyList<PomodoroAlert> alerts, bool requestPermission)
    {
        PermissionRequested.Add(requestPermission);
        if (ScheduleError is not null) return Task.FromException(ScheduleError);
        Scheduled.Add(alerts);
        Pending = alerts;
        return Task.CompletedTask;
    }

    /// <summary>Si no es null, <see cref="CancelAsync"/> espera a que se complete antes de quitar los avisos.</summary>
    public TaskCompletionSource? CancelGate { get; set; }
    /// <summary>Se completa al entrar en <see cref="CancelAsync"/>: marca que una operación (p. ej. una restauración) quedó pausada.</summary>
    public TaskCompletionSource CancelStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task CancelAsync()
    {
        CancelCount++;
        CancelStarted.TrySetResult();
        if (CancelGate is { } gate) await gate.Task;
        Pending = [];
    }
}

/// <summary>Sustituye al audio nativo: guarda los tonos reproducidos.</summary>
public sealed class FakeAlertSoundPlatform : IAlertSoundPlatformService
{
    public bool PlaysInBackground { get; set; } = true;
    public List<(string FileName, double Volume)> Played { get; } = [];
    public Exception? Error { get; set; }

    public Task PlayAsync(string fileName, double volume)
    {
        Played.Add((fileName, volume));
        return Error is null ? Task.CompletedTask : Task.FromException(Error);
    }
}

/// <summary>Fondo de la sesión: <see cref="Current"/> es lo que suena ahora (null, nada).</summary>
public sealed class FakeBackgroundSoundPlatform : IBackgroundSoundPlatformService
{
    public bool IsSupported => true;
    public BackgroundSoundSource? Current { get; private set; }
    public double Volume { get; private set; }
    public int Starts { get; private set; }
    public Exception? Error { get; set; }
    public event EventHandler? Failed { add { } remove { } }

    public Task PlayAsync(BackgroundSoundSource source, double volume)
    {
        Starts++;
        if (Error is not null) return Task.FromException(Error);
        (Current, Volume) = (source, volume);
        return Task.CompletedTask;
    }

    public void SetVolume(double volume, TimeSpan fade) => Volume = volume;
    public void Stop() => Current = null;
}

/// <summary>Reproductor de otra app: cada <see cref="Watch"/> queda en <see cref="Watches"/> para avisar y ver sus órdenes.</summary>
public sealed class FakeMusicPlayerPlatform : IMusicPlayerPlatformService
{
    public bool IsSupported => true;
    public List<FakeWatch> Watches { get; } = [];

    public IMusicPlayerWatch Watch(Action<MusicPlayerState?> onChanged)
    {
        var watch = new FakeWatch(onChanged);
        Watches.Add(watch);
        return watch;
    }

    public sealed class FakeWatch(Action<MusicPlayerState?> onChanged) : IMusicPlayerWatch
    {
        public List<string> Orders { get; } = [];
        public Exception? Error { get; set; }
        public bool IsDisposed { get; private set; }

        /// <summary>También después de liberarlo, como puede pasar en Windows.</summary>
        public void Publish(MusicPlayerState? state) => onChanged(state);
        public Task<bool> SetPlayingAsync(bool isPlaying) => Send(isPlaying ? "play" : "pause");
        public Task<bool> SkipNextAsync() => Send("next");
        public void Dispose() => IsDisposed = true;

        private Task<bool> Send(string order)
        {
            if (Error is not null) return Task.FromException<bool>(Error);
            Orders.Add(order);
            return Task.FromResult(true);
        }
    }
}

public sealed class FakeFocusScreenPlatform : IFocusScreenPlatformService
{
    public bool IsSupported { get; set; } = true;
    public void EnterFullScreen(Window window) { }
    public void ExitFullScreen() { }
    public void KeepSystemAwake(bool keepAwake) { }
}

/// <summary>Base de datos SQLite temporal que se borra al terminar cada prueba.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"));

    public TestDatabase()
    {
        Directory.CreateDirectory(_directory);
        FilePath = Path.Combine(_directory, DBManager.FileName);
        Db = new DBManager(FilePath);
    }

    public string FilePath { get; }
    public DBManager Db { get; }

    /// <summary>
    /// Ejecuta SQL directo sobre el archivo, con una conexión aparte. Sirve para simular estados que la app no produce
    /// (una fila borrada a mano, una copia de otra versión). Las escrituras de datos deben subir la revisión de logros
    /// igual que DBManager, o la caché de evaluación no se entera del cambio.
    /// </summary>
    public void ExecuteRaw(string sql, params object[] args)
    {
        using var raw = new SQLiteConnection(new SQLiteConnectionString(FilePath, SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: true));
        raw.Execute(sql, args);
    }

    /// <summary>Gestor apuntando a una carpeta inexistente: cualquier operación falla.</summary>
    public static DBManager CreateBroken() =>
        new(Path.Combine(Path.GetTempPath(), "StudyFlowTests", Guid.NewGuid().ToString("N"), "missing", DBManager.FileName));

    public async ValueTask DisposeAsync()
    {
        await Db.CloseAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* El sistema puede retener el archivo unos instantes; es una carpeta temporal. */ }
    }
}

/// <summary>Semana con la que los tests anotan el historial de metas cuando la semana concreta no importa.</summary>
public static class TestWeeks
{
    public static DateTime ThisWeek => DBManager.WeekStartOf(DateTime.Today);
}

/// <summary>Sustituye a <c>AppInfo.Current</c>: cuenta las veces que se abren los ajustes de la app.</summary>
public sealed class FakeAppInfo : IAppInfo
{
    public int SettingsOpened { get; private set; }
    public Exception? SettingsError { get; set; }
    public string PackageName => "com.studyflow.tests";
    public string Name => "StudyFlow";
    public string VersionString => "1.0";
    public Version Version => new(1, 0);
    public string BuildString => "1";
    public AppTheme RequestedTheme => AppTheme.Light;
    public AppPackagingModel PackagingModel => AppPackagingModel.Packaged;
    public LayoutDirection RequestedLayoutDirection => LayoutDirection.LeftToRight;

    public void ShowSettingsUI()
    {
        if (SettingsError is not null) throw SettingsError;
        SettingsOpened++;
    }
}

/// <summary>Sustituye a <c>Share.Default</c>: guarda las peticiones y una copia de los archivos al compartirlos.</summary>
public sealed class FakeShare : IShare
{
    public List<ShareFileRequest> FileRequests { get; } = [];
    public List<ShareMultipleFilesRequest> MultipleFilesRequests { get; } = [];
    /// <summary>Contenido de cada archivo compartido en el momento de compartirlo, por nombre.</summary>
    public Dictionary<string, byte[]> SharedContents { get; } = [];
    public Exception? Error { get; set; }

    public Task RequestAsync(ShareTextRequest request) => throw new NotSupportedException();

    public Task RequestAsync(ShareFileRequest request)
    {
        if (Error is not null) throw Error;
        FileRequests.Add(request);
        Capture(request.File!);
        return Task.CompletedTask;
    }

    public Task RequestAsync(ShareMultipleFilesRequest request)
    {
        if (Error is not null) throw Error;
        MultipleFilesRequests.Add(request);
        foreach (var file in request.Files!) Capture(file);
        return Task.CompletedTask;
    }

    private void Capture(ShareFile file) => SharedContents[Path.GetFileName(file.FullPath)] = File.ReadAllBytes(file.FullPath);
}

/// <summary>Sustituye a <c>FilePicker.Default</c>: devuelve <see cref="Result"/> (null = el usuario canceló).</summary>
public sealed class FakeFilePicker : IFilePicker
{
    public FileResult? Result { get; set; }
    public Exception? Error { get; set; }
    public List<PickOptions?> Requests { get; } = [];

    public Task<FileResult?> PickAsync(PickOptions? options = null)
    {
        Requests.Add(options);
        return Error is not null ? Task.FromException<FileResult?>(Error) : Task.FromResult(Result);
    }

    public Task<IEnumerable<FileResult?>> PickMultipleAsync(PickOptions? options = null) => throw new NotSupportedException();
}

/// <summary>Sustituye a <c>FileSystem.Current</c> con carpetas temporales.</summary>
public sealed class FakeFileSystem(string root) : IFileSystem
{
    public string CacheDirectory { get; } = Directory.CreateDirectory(Path.Combine(root, "cache")).FullName;
    public string AppDataDirectory { get; } = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
    public Task<Stream> OpenAppPackageFileAsync(string filename) => throw new NotSupportedException();
    public Task<bool> AppPackageFileExistsAsync(string filename) => Task.FromResult(false);
}

/// <summary>
/// Delega en un servicio real de logros, pero <see cref="GetProfileAsync"/> falla las primeras
/// <paramref name="profileFailures"/> veces (fallo transitorio, como una lectura bloqueada).
/// </summary>
public sealed class FlakyAchievementService(IAchievementService inner, int profileFailures) : IAchievementService
{
    public int ProfileFailuresLeft { get; private set; } = profileFailures;

    public int DataGeneration => inner.DataGeneration;
    public Task<AchievementEvaluation> EvaluateAsync() => inner.EvaluateAsync();
    public Task SaveAliasAsync(string? alias, int? expectedGeneration = null) => inner.SaveAliasAsync(alias, expectedGeneration);
    public Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null) =>
        inner.SetFeaturedAsync(achievementIds, expectedGeneration);
    public Task<CelebrationBatch> ClaimCelebrationsAsync() => inner.ClaimCelebrationsAsync();
    public Task DeleteCustomAsync(string id) => inner.DeleteCustomAsync(id);
    public void Invalidate() => inner.Invalidate();

    /// <summary>Hace que las próximas <paramref name="count"/> lecturas del perfil fallen.</summary>
    public void FailNextProfileReads(int count) => ProfileFailuresLeft = count;

    public Task<AchievementProfile> GetProfileAsync()
    {
        if (ProfileFailuresLeft == 0) return inner.GetProfileAsync();
        ProfileFailuresLeft--;
        return Task.FromException<AchievementProfile>(new InvalidOperationException("fallo transitorio simulado"));
    }
}

/// <summary>
/// Delega en un servicio real de logros y permite pausar sus operaciones (para probar estados intermedios),
/// o forzar el fallo de <see cref="EvaluateAsync"/> sin afectar a <see cref="ClaimCelebrationsAsync"/>.
/// Cada operación pausada avisa con su <c>...Started</c> en cuanto entra.
/// </summary>
public sealed class GatedAchievementService(IAchievementService inner) : IAchievementService
{
    public Exception? EvaluateError { get; set; }
    /// <summary>Cuántas evaluaciones han fallado por <see cref="EvaluateError"/>.</summary>
    public int EvaluateFailures { get; private set; }
    public TaskCompletionSource? EvaluateGate { get; set; }
    public TaskCompletionSource? ClaimGate { get; set; }
    public TaskCompletionSource? SaveAliasGate { get; set; }
    public TaskCompletionSource? ProfileGate { get; set; }
    /// <summary>Se completa al entrar en la operación; el test lo sustituye por uno nuevo antes de la llamada que vigila.</summary>
    public TaskCompletionSource EvaluateStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ClaimStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource SaveAliasStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ProfileStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int DataGeneration => inner.DataGeneration;

    public async Task<AchievementEvaluation> EvaluateAsync()
    {
        EvaluateStarted.TrySetResult();
        if (EvaluateGate is { } gate) await gate.Task;
        if (EvaluateError is not null)
        {
            EvaluateFailures++;
            throw EvaluateError;
        }
        return await inner.EvaluateAsync();
    }

    public async Task SaveAliasAsync(string? alias, int? expectedGeneration = null)
    {
        SaveAliasStarted.TrySetResult();
        if (SaveAliasGate is { } gate) await gate.Task;
        await inner.SaveAliasAsync(alias, expectedGeneration);
    }

    public Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null) =>
        inner.SetFeaturedAsync(achievementIds, expectedGeneration);

    public async Task<CelebrationBatch> ClaimCelebrationsAsync()
    {
        ClaimStarted.TrySetResult();
        if (ClaimGate is { } gate) await gate.Task;
        return await inner.ClaimCelebrationsAsync();
    }

    public async Task<AchievementProfile> GetProfileAsync()
    {
        ProfileStarted.TrySetResult();
        if (ProfileGate is { } gate) await gate.Task;
        return await inner.GetProfileAsync();
    }

    public Task DeleteCustomAsync(string id) => inner.DeleteCustomAsync(id);
    public void Invalidate() => inner.Invalidate();
}

/// <summary>Sustituye a la entrega de archivos de la plataforma (compartir o «Guardar como»).</summary>
public sealed class FakeFileExportPlatform : IFileExportPlatformService
{
    /// <summary>Resultado de las entregas; por defecto se guarda en <c>C:\Destino</c>.</summary>
    public FileDeliveryResult Result { get; set; } = new(FileDeliveryOutcome.Saved, @"C:\Destino");
    public Exception? Error { get; set; }
    public List<(string Title, IReadOnlyList<ExportFile> Files, string? TypeDescription)> Deliveries { get; } = [];

    public Task<FileDeliveryResult> DeliverFileAsync(string title, ExportFile file, string fileTypeDescription) =>
        Deliver(title, [file], fileTypeDescription);

    public Task<FileDeliveryResult> DeliverFilesAsync(string title, IReadOnlyList<ExportFile> files) => Deliver(title, files, null);

    private Task<FileDeliveryResult> Deliver(string title, IReadOnlyList<ExportFile> files, string? typeDescription)
    {
        if (Error is not null) return Task.FromException<FileDeliveryResult>(Error);
        Deliveries.Add((title, files, typeDescription));
        return Task.FromResult(Result);
    }
}
