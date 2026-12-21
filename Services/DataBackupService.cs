using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>Cómo terminó <see cref="DataBackupService.ExportCsvAsync"/> o <see cref="DataBackupService.CreateBackupAsync"/>.</summary>
public enum ExportOutcome
{
    /// <summary>Se abrió el menú de compartir (Android, iOS).</summary>
    Shared,
    /// <summary>Se guardó con el diálogo «Guardar como» (Windows); la ruta está en <see cref="ExportResult.Location"/>.</summary>
    Saved,
    /// <summary>El usuario cerró el diálogo de guardar: no hay que mostrar ni éxito ni error.</summary>
    Cancelled,
    /// <summary>Solo exportación: no hay sesiones ni objetivos y no se generó nada.</summary>
    NoData
}

/// <param name="Location">Con <see cref="ExportOutcome.Saved"/>: archivo (copia) o carpeta (CSV) donde se guardó.</param>
public sealed record ExportResult(ExportOutcome Outcome, string? Location = null);

/// <summary>
/// Copia elegida con <see cref="DataBackupService.PickBackupAsync"/>, ya copiada a la caché y validada.
/// Hay que consumirla con <see cref="DataBackupService.RestoreAsync"/> o <see cref="DataBackupService.DiscardPickedBackup"/>.
/// </summary>
/// <param name="LocalPath">Copia temporal en la caché de la app.</param>
/// <param name="FileName">Nombre del archivo original, para mostrarlo.</param>
public sealed record PickedBackup(string LocalPath, string FileName, BackupInfo Info);

/// <summary>Fallo de exportación, copia o restauración. <see cref="Exception.Message"/> ya está listo para mostrarlo.</summary>
public sealed class BackupException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// Exporta los datos a CSV, crea copias de seguridad de la BD y las restaura. Los archivos se generan en
/// subcarpetas de la caché (<c>export/</c>, <c>backup/</c>, <c>restore/</c>) que se vacían antes de cada uso, porque
/// el menú de compartir puede seguir leyéndolos después de que <see cref="IFileExportPlatformService"/> vuelva.
/// </summary>
/// <remarks>
/// Los métodos públicos deben llamarse desde el hilo principal: <see cref="IFileExportPlatformService"/> e <see cref="IFilePicker"/> lo
/// necesitan. Por eso el trabajo de archivos va en <see cref="Task.Run(Func{Task})"/> y se espera <b>sin</b>
/// <c>ConfigureAwait(false)</c>, para volver al hilo principal antes de esas llamadas y antes de avisar a
/// <see cref="StudySessionService"/> (lanza eventos que escuchan las pantallas).
/// </remarks>
public sealed class DataBackupService(DBManager db, IFileExportPlatformService exporter, IFilePicker filePicker, IFileSystem fileSystem,
    TimeProvider time, StudyReminderService reminders, StudySessionService session, ILogger<DataBackupService> logger, IAchievementService? achievements = null,
    IActiveRoomGate? rooms = null)
{
    public static string ExportShareTitle => AppResources.DataBackup_ExportShareTitle;
    public static string BackupShareTitle => AppResources.DataBackup_BackupShareTitle;
    public static string PickerTitle => AppResources.DataBackup_PickerTitle;
    /// <summary>Nombre del tipo de archivo en el diálogo «Guardar como» de Windows.</summary>
    public static string BackupFileTypeDescription => AppResources.DataBackup_BackupFileTypeDescription;
    public static string DeletedGoalLabel => AppResources.DataBackup_DeletedGoalLabel;

    public static string ExportFailedMessage => AppResources.DataBackup_ExportFailed;
    public static string BackupFailedMessage => AppResources.DataBackup_BackupFailed;
    public static string PickFailedMessage => AppResources.DataBackup_PickFailed;
    public static string NotSqliteMessage => AppResources.DataBackup_NotSqlite;
    public static string NotStudyFlowMessage => AppResources.DataBackup_NotStudyFlow;
    public static string NewerVersionMessage => AppResources.DataBackup_NewerVersion;
    public static string SessionInProgressMessage => AppResources.DataBackup_SessionInProgress;
    public static string RoomInProgressMessage => AppResources.DataBackup_RoomInProgress;
    public static string RestoreFailedMessage => AppResources.DataBackup_RestoreFailed;
    public static string TooLargeMessage => AppResources.DataBackup_TooLarge;

    /// <summary>Tamaño máximo de una copia que se acepta restaurar (512 MB).</summary>
    public const long DefaultMaxBackupBytes = 512L * 1024 * 1024;

    /// <summary>
    /// Tipo MIME de la copia al compartirla. Se usa el genérico <c>application/octet-stream</c> y no
    /// <c>application/vnd.sqlite3</c>: todos los destinos (Drive, Archivos, correo, Bluetooth…) lo aceptan y lo
    /// guardan tal cual, mientras que el tipo de SQLite no lo reconocen todos y alguno filtra o renombra el archivo.
    /// </summary>
    public const string BackupContentType = "application/octet-stream";
    public const string CsvContentType = "text/csv";

    internal const string ExportFolder = "export";
    internal const string BackupFolder = "backup";
    internal const string RestoreFolder = "restore";

    /// <summary>Cabecera de todo archivo SQLite 3: «SQLite format 3» y un byte nulo.</summary>
    private static readonly byte[] SqliteHeader = "SQLite format 3\0"u8.ToArray();
    // Los archivos temporales anteriores a esta instancia son de otras ejecuciones: CleanupTemporaryFiles los borra.
    private readonly DateTime _createdAtUtc = time.GetUtcNow().UtcDateTime;

    private const char Separator = ';';
    private const string NewLine = "\r\n";
    // UTF-8 con BOM: Excel lo necesita para leer bien las tildes.
    private static readonly UTF8Encoding CsvEncoding = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// Abre el archivo elegido. Los tests lo sustituyen porque <see cref="FileBase.OpenReadAsync"/> no está
    /// implementado en el destino <c>net10.0</c>.
    /// </summary>
    internal Func<FileResult, Task<Stream>> OpenPickedFileAsync { get; init; } = file => file.OpenReadAsync();

    /// <summary>Límite de tamaño de la copia elegida; los tests lo bajan.</summary>
    internal long MaxBackupBytes { get; init; } = DefaultMaxBackupBytes;

    /// <summary>
    /// Se puede restaurar si no hay una sesión iniciada ni una sala de estudio activa: la restauración las borraría (y el
    /// objetivo de la sala podría dejar de existir).
    /// </summary>
    public bool CanRestore => RestoreBlockedMessage is null;

    /// <summary>Por qué no se puede restaurar ahora, o null si se puede.</summary>
    public string? RestoreBlockedMessage =>
        session.HasStarted ? SessionInProgressMessage
        : rooms?.HasActiveRoom == true ? RoomInProgressMessage
        : null;

    /// <summary>
    /// Genera <c>studyflow-sesiones-AAAA-MM-DD.csv</c> y <c>studyflow-objetivos-AAAA-MM-DD.csv</c> (fecha local) y los
    /// entrega con <see cref="IFileExportPlatformService"/>: menú de compartir en Android/iOS; en Windows, los dos en la
    /// carpeta elegida. Formato para Excel en español: UTF-8 con BOM, <c>;</c> y CRLF.
    /// </summary>
    /// <remarks>
    /// Contra la inyección de fórmulas, los textos del usuario (tema, objetivo, nota) que empiezan por <c>=</c>,
    /// <c>+</c>, <c>-</c>, <c>@</c>, tabulador o retorno de carro se exportan con un apóstrofo delante
    /// (<c>-5 min</c> → <c>'-5 min</c>). Es una contrapartida aceptada: el apóstrofo aparece en el texto.
    /// </remarks>
    /// <returns><see cref="ExportOutcome.NoData"/> si no hay sesiones ni objetivos; <see cref="ExportOutcome.Cancelled"/>
    /// si el usuario cerró el diálogo de guardar.</returns>
    /// <exception cref="BackupException">Falló la lectura, la escritura o la entrega.</exception>
    public async Task<ExportResult> ExportCsvAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Sin ConfigureAwait(false): compartir y los diálogos de guardar necesitan el hilo principal.
            var files = await Task.Run(() => WriteCsvFilesAsync(cancellationToken), cancellationToken);
            if (files is null) return new ExportResult(ExportOutcome.NoData);
            var delivery = await exporter.DeliverFilesAsync(ExportShareTitle, [.. files.Select(f => new ExportFile(f, CsvContentType))]);
            return ToResult(delivery);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "No se pudieron exportar los datos a CSV.");
            throw new BackupException(ExportFailedMessage, ex);
        }
    }

    /// <summary>
    /// Copia la BD (<c>VACUUM INTO</c>) a <c>studyflow-copia-AAAA-MM-DD-HHmm.db3</c> en la caché y la entrega: menú de
    /// compartir en Android/iOS; «Guardar como» en Windows.
    /// </summary>
    /// <returns><see cref="ExportOutcome.Shared"/>, <see cref="ExportOutcome.Saved"/> (con la ruta) o
    /// <see cref="ExportOutcome.Cancelled"/>; nunca <see cref="ExportOutcome.NoData"/>.</returns>
    /// <exception cref="BackupException">Falló la copia o la entrega.</exception>
    public async Task<ExportResult> CreateBackupAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = await Task.Run(() => WriteBackupAsync(cancellationToken), cancellationToken);
            var delivery = await exporter.DeliverFileAsync(BackupShareTitle, new ExportFile(path, BackupContentType), BackupFileTypeDescription);
            return ToResult(delivery);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "No se pudo crear la copia de seguridad.");
            throw new BackupException(BackupFailedMessage, ex);
        }
    }

    private static ExportResult ToResult(FileDeliveryResult delivery) => delivery.Outcome switch
    {
        FileDeliveryOutcome.Saved => new ExportResult(ExportOutcome.Saved, delivery.Location),
        FileDeliveryOutcome.Cancelled => new ExportResult(ExportOutcome.Cancelled),
        _ => new ExportResult(ExportOutcome.Shared)
    };

    /// <summary>
    /// Deja elegir un archivo, lo copia a la caché y comprueba que sea una copia restaurable. No cambia ningún dato.
    /// </summary>
    /// <returns>La copia validada, o <see langword="null"/> si el usuario canceló.</returns>
    /// <exception cref="BackupException">El archivo no es válido (mensaje según el motivo) o no se pudo leer. La copia
    /// temporal ya se borró.</exception>
    public async Task<PickedBackup?> PickBackupAsync(CancellationToken cancellationToken = default)
    {
        FileResult? file;
        try
        {
            file = await filePicker.PickAsync(CreatePickOptions());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "No se pudo abrir el selector de archivos.");
            throw new BackupException(PickFailedMessage, ex);
        }
        if (file is null) return null;
        return await Task.Run(() => CopyAndInspectAsync(file, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> HasStoredRoomAsync()
    {
        try
        {
            return await db.GetActiveRoomSessionAsync() is not null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo comprobar si hay una sala de estudio guardada antes de restaurar.");
            return false;
        }
    }

    /// <summary>
    /// Sustituye todos los datos por los de <paramref name="backup"/> y reprograma los recordatorios restaurados (sin
    /// pedir permiso). La confirmación del usuario se pide antes, fuera de aquí. Siempre borra la copia temporal.
    /// </summary>
    /// <exception cref="BackupException">Hay una sesión iniciada o una sala de estudio activa (<see cref="CanRestore"/>), la
    /// copia no es válida o la restauración falló (SQLite bloqueada, error de E/S…); en ese caso la BD actual queda intacta.</exception>
    public async Task RestoreAsync(PickedBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var blocked = RestoreBlockedMessage;
        // La compuerta puede no estar fijada aún (sin restaurar la sesión): se comprueba también la fila de la sala.
        if (blocked is null && rooms is not null && await HasStoredRoomAsync()) blocked = RoomInProgressMessage;
        if (blocked is not null)
        {
            await Task.Run(() => DeleteFile(backup.LocalPath), CancellationToken.None);
            throw new BackupException(blocked);
        }

        try
        {
            // Sin ConfigureAwait(false): ClearIdleGoal lanza StateChanged, que escuchan las pantallas.
            await Task.Run(() => RestoreAndDeleteAsync(backup.LocalPath, cancellationToken), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidBackupException ex)
        {
            // También NotStudyFlow si la copia no se puede migrar a la versión actual.
            logger.LogWarning(ex, "DBManager rechazó la copia al restaurarla ({Reason}).", ex.Reason);
            throw new BackupException(MessageFor(ex.Reason), ex);
        }
        catch (Exception ex)
        {
            // SQLiteException («database is locked» tras 10 s), IOException al copiar…: el volcado es transaccional y
            // la BD actual queda intacta, así que el mensaje «Tus datos no han cambiado» es cierto.
            logger.LogError(ex, "No se pudo restaurar la copia de seguridad.");
            throw new BackupException(RestoreFailedMessage, ex);
        }

        session.ClearIdleGoal();
        await RescheduleRemindersAsync();
    }

    /// <summary>Borra la copia temporal de una copia elegida que no se va a restaurar. No lanza.</summary>
    public void DiscardPickedBackup(PickedBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        DeleteFile(backup.LocalPath);
    }

    /// <summary>
    /// Borra los CSV, copias y archivos elegidos que dejaron ejecuciones anteriores en <c>export/</c>, <c>backup/</c> y
    /// <c>restore/</c>. Solo toca archivos anteriores a la creación de este servicio, así que no interfiere con una
    /// exportación, copia o restauración de esta ejecución. Hace E/S: llamar fuera del hilo principal. No lanza.
    /// </summary>
    public void CleanupTemporaryFiles()
    {
        foreach (var name in new[] { ExportFolder, BackupFolder, RestoreFolder })
        {
            try
            {
                var folder = Path.Combine(fileSystem.CacheDirectory, name);
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    if (File.GetLastWriteTimeUtc(file) < _createdAtUtc) DeleteFile(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "No se pudo limpiar la carpeta temporal {Folder}.", name);
            }
        }
    }

    /// <summary>Texto para el usuario según el motivo por el que se rechazó una copia.</summary>
    public static string MessageFor(InvalidBackupReason reason) => reason switch
    {
        InvalidBackupReason.NotStudyFlow => NotStudyFlowMessage,
        InvalidBackupReason.NewerVersion => NewerVersionMessage,
        _ => NotSqliteMessage
    };

    /// <summary>
    /// CSV de sesiones: Fecha (local), Hora de inicio (local), Duración (min), Duración (s), Tema, Objetivo y Nota.
    /// </summary>
    internal static string BuildSessionsCsv(IEnumerable<SessionExportRow> rows, TimeZoneInfo zone)
    {
        var csv = new StringBuilder();
        AppendRow(csv, AppResources.DataBackup_CsvDate, AppResources.DataBackup_CsvStartTime, AppResources.DataBackup_CsvDurationMinutes,
            AppResources.DataBackup_CsvDurationSeconds, AppResources.DataBackup_CsvTopic, AppResources.DataBackup_CsvGoal, AppResources.DataBackup_CsvNote);
        foreach (var row in rows)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(row.StartedAtUtc, DateTimeKind.Utc), zone);
            AppendRow(csv,
                local.ToString("yyyy-MM-dd", Invariant),
                local.ToString("HH:mm", Invariant),
                StudyStatsService.ToMinutes(row.DurationSeconds).ToString(Invariant),
                row.DurationSeconds.ToString(Invariant),
                Text(row.TopicName),
                Text(row.GoalTitle ?? DeletedGoalLabel),
                Text(row.Notes));
        }
        return csv.ToString();
    }

    /// <summary>CSV de objetivos: Tema, Objetivo, Prioridad, Estado, Duración estimada (min) y Estudiado (min).</summary>
    internal static string BuildGoalsCsv(IEnumerable<GoalExportRow> rows)
    {
        var csv = new StringBuilder();
        AppendRow(csv, AppResources.DataBackup_CsvTopic, AppResources.DataBackup_CsvGoal, AppResources.DataBackup_CsvPriority,
            AppResources.DataBackup_CsvStatus, AppResources.DataBackup_CsvEstimatedMinutes, AppResources.DataBackup_CsvStudiedMinutes);
        foreach (var row in rows)
        {
            AppendRow(csv,
                Text(row.TopicName),
                Text(row.Title),
                PriorityLabel(row.Priority),
                StudyGoal.GetStatusLabel(row.Status),
                row.EstimatedMinutes.ToString(Invariant),
                StudyStatsService.ToMinutes(row.StudiedSeconds).ToString(Invariant));
        }
        return csv.ToString();
    }

    /// <summary>
    /// Texto escrito por el usuario: si empieza por <c>= + - @</c>, tabulador o retorno de carro, se antepone
    /// <c>'</c> para que la hoja de cálculo no lo interprete como fórmula.
    /// </summary>
    internal static string Text(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty
        : value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value
        : value;

    /// <summary>Entrecomilla (RFC 4180) si el campo tiene el separador, comillas o saltos de línea.</summary>
    internal static string Escape(string field) =>
        field.AsSpan().IndexOfAny([Separator, '"', '\r', '\n']) >= 0
            ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : field;

    internal static string PriorityLabel(GoalPriority priority) => priority switch
    {
        GoalPriority.Baja => AppResources.DataBackup_PriorityLow,
        GoalPriority.Media => AppResources.DataBackup_PriorityMedium,
        GoalPriority.Alta => AppResources.DataBackup_PriorityHigh,
        _ => priority.ToString()
    };

    private static void AppendRow(StringBuilder csv, params ReadOnlySpan<string> fields)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0) csv.Append(Separator);
            csv.Append(Escape(fields[i]));
        }
        csv.Append(NewLine);
    }

    /// <returns>Rutas de los dos CSV, o <see langword="null"/> si no hay datos.</returns>
    private async Task<string[]?> WriteCsvFilesAsync(CancellationToken cancellationToken)
    {
        var sessionsTask = db.GetSessionsForExportAsync();
        var goalsTask = db.GetGoalsForExportAsync();
        await Task.WhenAll(sessionsTask, goalsTask).ConfigureAwait(false);
        var sessions = await sessionsTask.ConfigureAwait(false);
        var goals = await goalsTask.ConfigureAwait(false);
        if (sessions.Count == 0 && goals.Count == 0) return null;
        cancellationToken.ThrowIfCancellationRequested();

        var folder = PrepareFolder(ExportFolder);
        var date = time.GetLocalNow().ToString("yyyy-MM-dd", Invariant);
        var sessionsPath = Path.Combine(folder, $"studyflow-sesiones-{date}.csv");
        var goalsPath = Path.Combine(folder, $"studyflow-objetivos-{date}.csv");
        await WriteTextAsync(sessionsPath, BuildSessionsCsv(sessions, time.LocalTimeZone), cancellationToken).ConfigureAwait(false);
        await WriteTextAsync(goalsPath, BuildGoalsCsv(goals), cancellationToken).ConfigureAwait(false);
        return [sessionsPath, goalsPath];
    }

    private static async Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(path, append: false, CsvEncoding);
        await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> WriteBackupAsync(CancellationToken cancellationToken)
    {
        var folder = PrepareFolder(BackupFolder);
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(folder, $"studyflow-copia-{time.GetLocalNow().ToString("yyyy-MM-dd-HHmm", Invariant)}.db3");
        await db.BackupToAsync(path).ConfigureAwait(false);
        return path;
    }

    private async Task<PickedBackup> CopyAndInspectAsync(FileResult file, CancellationToken cancellationToken)
    {
        var localPath = Path.Combine(PrepareFolder(RestoreFolder), $"{Guid.NewGuid():N}.db3");
        try
        {
            await using (var source = await OpenPickedFileAsync(file).ConfigureAwait(false))
                await CopyBackupAsync(source, localPath, cancellationToken).ConfigureAwait(false);
            var info = await DBManager.InspectBackupAsync(localPath).ConfigureAwait(false);
            return new PickedBackup(localPath, file.FileName, info);
        }
        catch (BackupException ex)
        {
            DeleteFile(localPath);
            logger.LogInformation(ex, "Se rechazó el archivo elegido: {Reason}", ex.Message);
            throw;
        }
        catch (InvalidBackupException ex)
        {
            DeleteFile(localPath);
            logger.LogInformation(ex, "Se eligió un archivo que no es una copia restaurable ({Reason}).", ex.Reason);
            throw new BackupException(MessageFor(ex.Reason), ex);
        }
        catch (OperationCanceledException)
        {
            DeleteFile(localPath);
            throw;
        }
        catch (Exception ex)
        {
            DeleteFile(localPath);
            logger.LogError(ex, "No se pudo copiar el archivo elegido.");
            throw new BackupException(PickFailedMessage, ex);
        }
    }

    /// <summary>
    /// Copia <paramref name="source"/> (que puede no admitir búsqueda) a <paramref name="localPath"/>. Antes de crear
    /// el archivo comprueba la cabecera de SQLite y, si el stream conoce su longitud, el tamaño; si no la conoce, corta
    /// la copia al pasar de <see cref="MaxBackupBytes"/>.
    /// </summary>
    /// <exception cref="InvalidBackupException">No empieza por la cabecera de SQLite (no se copia nada).</exception>
    /// <exception cref="BackupException">Supera <see cref="MaxBackupBytes"/>.</exception>
    private async Task CopyBackupAsync(Stream source, string localPath, CancellationToken cancellationToken)
    {
        if (source.CanSeek && source.Length > MaxBackupBytes) throw new BackupException(TooLargeMessage);

        var header = new byte[SqliteHeader.Length];
        var headerLength = await source.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);
        if (headerLength != header.Length || !header.AsSpan().SequenceEqual(SqliteHeader))
            throw new InvalidBackupException(InvalidBackupReason.NotSqlite);

        await using var target = File.Create(localPath);
        await target.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        long total = header.Length;
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBackupBytes) throw new BackupException(TooLargeMessage);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RestoreAndDeleteAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Desde aquí no se cancela: DBManager termina la sustitución o la revierte.
            await db.RestoreFromAsync(path).ConfigureAwait(false);
            if (achievements is not null)
            {
                try
                {
                    achievements.Invalidate();
                    var state = await db.GetAchievementEvaluationStateAsync().ConfigureAwait(false);
                    if (state.CatalogVersion < AchievementCatalog.Version || state.ProcessedRevision != state.DataRevision)
                        await achievements.EvaluateAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { logger.LogWarning(ex, "Queda pendiente la evaluación de logros de la copia restaurada."); }
            }
        }
        finally
        {
            DeleteFile(path);
        }
    }

    /// <summary>RescheduleAsync no lanza, pero un fallo aquí nunca debe deshacer una restauración ya hecha.</summary>
    private async Task RescheduleRemindersAsync()
    {
        try
        {
            await reminders.RescheduleAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron reprogramar los recordatorios tras restaurar la copia.");
        }
    }

    /// <summary>Crea la subcarpeta de la caché y borra lo que quedara de usos anteriores.</summary>
    private string PrepareFolder(string name)
    {
        var folder = Path.Combine(fileSystem.CacheDirectory, name);
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.EnumerateFiles(folder))
            DeleteFile(file);
        return folder;
    }

    private void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Queda en la caché: se vuelve a intentar al preparar la carpeta y el sistema puede limpiarla.
            logger.LogWarning(ex, "No se pudo borrar el archivo temporal {Path}.", path);
        }
    }

    private static PickOptions CreatePickOptions() => new()
    {
        PickerTitle = PickerTitle,
        FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            // Los .db3 no tienen un tipo MIME estándar y cada proveedor (Drive, Descargas…) informa uno distinto:
            // se acepta cualquiera y el archivo se valida después.
            [DevicePlatform.Android] = ["*/*"],
            [DevicePlatform.iOS] = ["public.data"],
            [DevicePlatform.MacCatalyst] = ["public.data"],
            [DevicePlatform.WinUI] = [".db3", ".db", ".sqlite"]
        })
    };
}
