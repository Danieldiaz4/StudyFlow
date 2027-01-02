using SQLite;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Data;

/// <summary>Inicializa SQLite y centraliza las operaciones de temas, objetivos, sesiones y sus tareas, bloques planificados, metas semanales, recordatorios, logros (también los propios), la cola social y la sala en curso.</summary>
public sealed class DBManager(string databasePath)
{
    public const string FileName = "studyflow.db3";
    /// <summary>Versión del esquema (<c>PRAGMA user_version</c>). Al cambiar tablas, súbela y añade su paso en <see cref="Migrate"/>.</summary>
    public const int SchemaVersion = 15;

    // Tablas que identifican una BD de StudyFlow desde v0 (antes del versionado ya existían).
    private static readonly string[] RequiredTables = [nameof(StudyTopic), nameof(StudyGoal), "StudySessions"];

    private readonly string _databasePath = databasePath;
    // sqlite-net comparte la conexión por ruta: tras CloseAsync, la siguiente operación vuelve a abrir el archivo.
    // La restauración no la cierra: vuelca los datos sobre ella (ver RestoreFromAsync).
    private readonly SQLiteAsyncConnection _database = new(databasePath);
    private readonly SemaphoreSlim _initializationLock = new(1, 1);
    private readonly SemaphoreSlim _achievementLock = new(1, 1);
    private volatile bool _initialized;
    private int _dataGeneration;

    /// <summary>
    /// Aumenta cada vez que <see cref="RestoreFromAsync"/> sustituye todos los datos. Las pantallas que conservan los
    /// datos en memoria entre visitas (Plan) la comparan con la de su última carga para saber si deben recargarlo todo.
    /// </summary>
    public int DataGeneration => Volatile.Read(ref _dataGeneration);

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        await _initializationLock.WaitAsync().ConfigureAwait(false);
        try { await InitializeCoreAsync().ConfigureAwait(false); }
        finally { _initializationLock.Release(); }
    }

    // Requiere tener _initializationLock.
    private async Task InitializeCoreAsync()
    {
        if (_initialized) return;
        // Temporales de una restauración interrumpida (la app se cerró a mitad).
        await Task.Run(() => DeleteRestoreFiles(Path.GetFileName(_databasePath) + RestoreFileMarker + "*")).ConfigureAwait(false);
        var version = await GetUserVersionAsync().ConfigureAwait(false);
        if (version > SchemaVersion) throw new InvalidBackupException(InvalidBackupReason.NewerVersion);
        if (version < SchemaVersion)
            await _database.RunInTransactionAsync(connection => Migrate(connection, version)).ConfigureAwait(false);
        _initialized = true;
    }

    // Cada paso lleva la BD a la versión siguiente sin perder datos. Los pasos publicados no se modifican.
    // Deben ser idempotentes: una instalación nueva ejecuta v1 con los modelos actuales, así que un
    // ALTER TABLE ADD COLUMN futuro debe comprobar antes la columna (o usar CreateTable, que solo añade lo que falta).
    private static void Migrate(SQLiteConnection connection, int version)
    {
        // v1: temas, objetivos y sesiones. Las BD anteriores al versionado (versión 0) ya tienen estas
        // tablas: CreateTables es idempotente y solo añade lo que falte.
        if (version < 1) connection.CreateTables<StudyTopic, StudyGoal, StudySession>();
        // v2: sesión en curso, para recuperar el cronómetro si el sistema cierra la app.
        if (version < 2) connection.CreateTable<ActiveStudySession>();
        // v3 (solo datos): los objetivos «por empezar» que ya tienen sesiones, terminadas o en curso, pasan a «en progreso».
        if (version < 3)
            connection.Execute(
                "UPDATE StudyGoal SET Status = ? WHERE Status = ? AND " +
                "(Id IN (SELECT GoalId FROM StudySessions) OR Id IN (SELECT GoalId FROM ActiveStudySession))",
                (int)GoalStatus.EnProgreso, (int)GoalStatus.PorEmpezar);
        // v4: metas semanales en minutos, una global y otra opcional por tema.
        if (version < 4) connection.CreateTable<WeeklyGoal>();
        // v5: modo Pomodoro de la sesión en curso. CreateTable solo añade las columnas que falten (valor 0 = Libre).
        if (version < 5) connection.CreateTable<ActiveStudySession>();
        // v6: historial de metas semanales. Las metas que ya existían cuentan desde la semana actual (no se sabe desde cuándo).
        if (version < 6)
        {
            connection.CreateTable<WeeklyGoalHistory>();
            var monday = WeekStartOf(DateTime.Now);
            foreach (var goal in connection.Table<WeeklyGoal>().ToList())
                connection.Insert(WeeklyGoalHistory.For(monday, goal.Id, goal.Minutes), "OR IGNORE");
        }
        // v7: recordatorios con hora y días. El recordatorio diario de IPreferences lo importa el servicio
        // con ImportLegacyReminderAsync: la BD no accede a las preferencias.
        if (version < 7) connection.CreateTable<StudyReminder>();
        // v8: perfil local, vitrina y evaluación durable de logros.
        if (version < 8)
        {
            connection.CreateTables(CreateFlags.None, typeof(AchievementUnlock), typeof(LocalProfile),
                typeof(FeaturedAchievement), typeof(AchievementEvaluationState));
            connection.Insert(new LocalProfile(), "OR IGNORE");
            // Sin sesiones válidas no hay historial que reconocer: el catálogo queda ya incorporado y el primer
            // logro se celebra aunque la primera evaluación llegue después de la primera sesión.
            EnsureAchievementState(connection);
        }
        // v9: cola sin conexión de publicaciones sociales (ligada a la cuenta, fuera de las copias de seguridad).
        if (version < 9) connection.CreateTable<SocialOutboxEntry>();
        // v10: sala de estudio en curso (ligada a la cuenta, fuera de las copias de seguridad).
        if (version < 10) connection.CreateTable<ActiveRoomSession>();
        // v11: tareas de las sesiones de estudio.
        if (version < 11) connection.CreateTable<SessionTask>();
        // v12: duración de la sesión Libre en curso (las que ya estaban abiertas quedan sin límite).
        if (version < 12) connection.CreateTable<ActiveStudySession>();
        // v13: bloques planificados de la semana.
        if (version < 13) connection.CreateTable<StudyBlock>();
        // v14: logros propios. v15: su icono (CreateTable añade la columna que falte).
        if (version < 15) connection.CreateTable<CustomAchievement>();
        connection.Execute($"PRAGMA user_version = {SchemaVersion}");
    }

    public async Task<int> GetSchemaVersionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await GetUserVersionAsync().ConfigureAwait(false);
    }

    private Task<int> GetUserVersionAsync() => _database.ExecuteScalarAsync<int>("PRAGMA user_version");

    /// <summary>Para la bienvenida también cuentan los temas sin objetivos y los objetivos archivados.</summary>
    public async Task<bool> HasTopicsOrGoalsAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.ExecuteScalarAsync<int>(
            $"SELECT EXISTS(SELECT 1 FROM {nameof(StudyTopic)}) OR EXISTS(SELECT 1 FROM {nameof(StudyGoal)})")
            .ConfigureAwait(false) != 0;
    }

    public async Task<List<StudyTopic>> GetTopicsAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<StudyTopic>().OrderBy(t => t.Name).ToListAsync().ConfigureAwait(false);
    }

    public async Task<StudyTopic?> GetTopicAsync(string id)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.FindAsync<StudyTopic>(id).ConfigureAwait(false);
    }

    public async Task<List<StudyGoal>> GetGoalsAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<StudyGoal>().ToListAsync().ConfigureAwait(false);
    }

    public async Task<StudyGoal?> GetGoalAsync(string id)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.FindAsync<StudyGoal>(id).ConfigureAwait(false);
    }

    public async Task<int> CountPendingGoalsAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) FROM {nameof(StudyGoal)} WHERE {nameof(StudyGoal.Status)} IN (?, ?)",
            (int)GoalStatus.PorEmpezar, (int)GoalStatus.EnProgreso).ConfigureAwait(false);
    }

    /// <summary>Guarda el objetivo y, si se indica, su tema nuevo en la misma transacción.</summary>
    public async Task SaveGoalAsync(StudyGoal goal, StudyTopic? newTopic = null)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                if (newTopic is not null) connection.InsertOrReplace(newTopic);
                connection.InsertOrReplace(goal);
                IncrementAchievementRevision(connection);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    public async Task DeleteGoalAsync(StudyGoal goal)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                connection.Delete<StudyGoal>(goal.Id);
                connection.Execute(
                    $"DELETE FROM {SessionTasksTable} WHERE {nameof(SessionTask.GoalId)} = ? AND {nameof(SessionTask.SessionId)} IS NULL", goal.Id);
                connection.Execute($"DELETE FROM {StudyBlocksTable} WHERE {nameof(StudyBlock.GoalId)} = ?", goal.Id);
                IncrementAchievementRevision(connection);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    public async Task SaveSessionAsync(StudySession session)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                // Antes de insertar: si hubiera que recrear la fila de estado, la sesión nueva no cuenta como historial.
                IncrementAchievementRevision(connection);
                connection.Insert(session);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    public async Task<ActiveStudySession?> GetActiveSessionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.FindAsync<ActiveStudySession>(ActiveStudySession.SingletonId).ConfigureAwait(false);
    }

    /// <summary>Guarda la sesión en curso y, en la misma transacción, pone su objetivo en progreso si estaba por empezar.</summary>
    public async Task SaveActiveSessionAsync(ActiveStudySession active)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                connection.InsertOrReplace(active);
                MarkGoalInProgress(connection, active.GoalId);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    public async Task DeleteActiveSessionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        await _database.DeleteAsync<ActiveStudySession>(ActiveStudySession.SingletonId).ConfigureAwait(false);
    }

    /// <summary>
    /// Registra la sesión terminada y borra la sesión en curso en la misma transacción. También pone el objetivo
    /// en progreso por si no se pudo guardar al empezar, liga a la sesión las tareas hechas del objetivo y las deja en
    /// <see cref="StudySession.CompletedTasks"/>.
    /// </summary>
    public async Task FinishActiveSessionAsync(StudySession session)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                // Antes de insertar: si hubiera que recrear la fila de estado, la sesión nueva no cuenta como historial.
                IncrementAchievementRevision(connection);
                connection.Insert(session);
                connection.Delete<ActiveStudySession>(ActiveStudySession.SingletonId);
                MarkGoalInProgress(connection, session.GoalId);
                connection.Execute(
                    $"UPDATE {SessionTasksTable} SET {nameof(SessionTask.SessionId)} = ? WHERE {nameof(SessionTask.GoalId)} = ? " +
                    $"AND {nameof(SessionTask.IsDone)} = 1 AND {nameof(SessionTask.SessionId)} IS NULL", session.Id, session.GoalId);
                session.CompletedTasks = [.. connection.Table<SessionTask>().Where(t => t.SessionId == session.Id)
                    .OrderBy(t => t.CreatedAtUtc).Select(t => t.Title)];
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    /// <summary>
    /// Reduce la duración de una sesión del historial; nunca la aumenta. Falso si ya no existe o no dura más que
    /// <paramref name="seconds"/>.
    /// </summary>
    public Task<bool> ReduceSessionDurationAsync(string id, int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        return WithAchievementsAsync(async () =>
        {
            var changed = 0;
            await _database.RunInTransactionAsync(connection =>
            {
                changed = connection.Execute(
                    $"UPDATE StudySessions SET {nameof(StudySession.DurationSeconds)} = ? " +
                    $"WHERE {nameof(StudySession.Id)} = ? AND {nameof(StudySession.DurationSeconds)} > ?", seconds, id, seconds);
                if (changed > 0) IncrementAchievementRevision(connection);
            }).ConfigureAwait(false);
            return changed > 0;
        });
    }

    /// <summary>Borra una sesión del historial con las tareas que se completaron en ella.</summary>
    public Task DeleteSessionAsync(string id) => WithAchievementsAsync(async () =>
    {
        await _database.RunInTransactionAsync(connection =>
        {
            connection.Execute($"DELETE FROM {SessionTasksTable} WHERE {nameof(SessionTask.SessionId)} = ?", id);
            if (connection.Delete<StudySession>(id) > 0) IncrementAchievementRevision(connection);
        }).ConfigureAwait(false);
        return true;
    });

    private const string SessionTasksTable = "SessionTasks";

    /// <summary>Tareas abiertas del objetivo (también las hechas que aún no pertenecen a una sesión), por orden de creación.</summary>
    public async Task<List<SessionTask>> GetOpenSessionTasksAsync(string goalId)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<SessionTask>()
            .Where(t => t.GoalId == goalId && t.SessionId == null)
            .OrderBy(t => t.CreatedAtUtc)
            .ToListAsync().ConfigureAwait(false);
    }

    // Las escrituras de tareas comparten exclusión con la restauración, como las de sesiones.
    public Task AddSessionTaskAsync(SessionTask task) =>
        WithAchievementsAsync(() => _database.InsertAsync(task));

    /// <summary>Marca o desmarca una tarea abierta; si ya pertenece a una sesión, no cambia.</summary>
    public Task SetSessionTaskDoneAsync(string id, bool isDone) =>
        WithAchievementsAsync(() => _database.ExecuteAsync(
            $"UPDATE {SessionTasksTable} SET {nameof(SessionTask.IsDone)} = ? WHERE {nameof(SessionTask.Id)} = ? AND {nameof(SessionTask.SessionId)} IS NULL",
            isDone, id));

    /// <summary>Quita una tarea abierta; si ya pertenece a una sesión, sigue en el historial.</summary>
    public Task DeleteSessionTaskAsync(string id) =>
        WithAchievementsAsync(() => _database.ExecuteAsync(
            $"DELETE FROM {SessionTasksTable} WHERE {nameof(SessionTask.Id)} = ? AND {nameof(SessionTask.SessionId)} IS NULL", id));

    private const string StudyBlocksTable = "StudyBlocks";

    /// <summary>
    /// Bloques planificados de <paramref name="firstDay"/> a <paramref name="lastDay"/> (incluidos) y, en la misma consulta,
    /// los de días anteriores a <paramref name="today"/> sin revisar. Por día y, dentro de él, en el orden en que se crearon.
    /// </summary>
    public async Task<List<StudyBlock>> GetStudyBlocksAsync(DateTime firstDay, DateTime lastDay, DateTime today)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<StudyBlock>(
            $"SELECT * FROM {StudyBlocksTable} WHERE ({nameof(StudyBlock.Day)} >= ? AND {nameof(StudyBlock.Day)} <= ?) " +
            $"OR ({nameof(StudyBlock.Day)} < ? AND {nameof(StudyBlock.IsReviewed)} = 0) " +
            $"ORDER BY {nameof(StudyBlock.Day)}, {nameof(StudyBlock.CreatedAtUtc)}, rowid",
            StudyBlock.DayKey(firstDay), StudyBlock.DayKey(lastDay), StudyBlock.DayKey(today)).ConfigureAwait(false);
    }

    public async Task<int> CountStudyBlocksAsync(DateTime day)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.ExecuteScalarAsync<int>(
            $"SELECT COUNT(*) FROM {StudyBlocksTable} WHERE {nameof(StudyBlock.Day)} = ?", StudyBlock.DayKey(day)).ConfigureAwait(false);
    }

    // Las escrituras de bloques comparten exclusión con la restauración, como las de tareas.
    public Task AddStudyBlockAsync(StudyBlock block) => WithAchievementsAsync(() => _database.InsertAsync(block));

    public Task SetStudyBlockMinutesAsync(string id, int minutes) =>
        WithAchievementsAsync(() => _database.ExecuteAsync(
            $"UPDATE {StudyBlocksTable} SET {nameof(StudyBlock.Minutes)} = ? WHERE {nameof(StudyBlock.Id)} = ?", minutes, id));

    /// <summary>
    /// Pasa bloques a otro día en una transacción. Con minutos ya estudiados, el bloque original se queda en su día con esos
    /// minutos y solo se mueve lo que falta. Se añaden al final del día, tras lo que ya tenía. Los que ya no existen se ignoran.
    /// </summary>
    public Task MoveStudyBlocksAsync(IReadOnlyCollection<(string Id, int StudiedMinutes)> blocks, DateTime day, DateTime movedAtUtc) =>
        WithAchievementsAsync(async () =>
        {
            await _database.RunInTransactionAsync(connection =>
            {
                foreach (var (id, studied) in blocks)
                {
                    if (connection.Find<StudyBlock>(id) is not { } block) continue;
                    if (studied > 0 && studied < block.Minutes)
                    {
                        connection.Insert(new StudyBlock
                        {
                            GoalId = block.GoalId, Date = day, Minutes = block.Minutes - studied, CreatedAtUtc = movedAtUtc
                        });
                        block.Minutes = studied;
                    }
                    else
                    {
                        block.Date = day;
                        block.CreatedAtUtc = movedAtUtc;
                        block.IsReviewed = false;
                    }
                    connection.Update(block);
                }
            }).ConfigureAwait(false);
            return true;
        });

    public Task DeleteStudyBlocksAsync(IReadOnlyCollection<string> ids) =>
        WithAchievementsAsync(async () =>
        {
            await _database.RunInTransactionAsync(connection =>
            {
                foreach (var id in ids) connection.Delete<StudyBlock>(id);
            }).ConfigureAwait(false);
            return true;
        });

    /// <summary>Da por revisados los bloques de días anteriores a <paramref name="today"/>.</summary>
    public Task MarkPastStudyBlocksReviewedAsync(DateTime today) =>
        WithAchievementsAsync(() => _database.ExecuteAsync(
            $"UPDATE {StudyBlocksTable} SET {nameof(StudyBlock.IsReviewed)} = 1 " +
            $"WHERE {nameof(StudyBlock.Day)} < ? AND {nameof(StudyBlock.IsReviewed)} = 0", StudyBlock.DayKey(today)));

    /// <summary>
    /// Segundos estudiados por fecha local de inicio y objetivo, ambos días incluidos. Como en
    /// <see cref="GetDailyStudySecondsAsync"/>, cada sesión cuenta entera para el día en que empezó.
    /// </summary>
    public async Task<Dictionary<(DateTime Day, string GoalId), int>> GetStudiedSecondsByDayAndGoalAsync(
        DateTime firstDay, DateTime lastDay, TimeZoneInfo zone)
    {
        await InitializeAsync().ConfigureAwait(false);
        var fromUtc = DateTime.SpecifyKind(firstDay.Date, DateTimeKind.Utc).AddHours(-14);
        var toUtc = DateTime.SpecifyKind(lastDay.Date, DateTimeKind.Utc).AddDays(1).AddHours(14);
        var sessions = await _database.QueryAsync<GoalSessionTime>(
            $"SELECT {nameof(StudySession.GoalId)}, {nameof(StudySession.StartedAtUtc)}, {nameof(StudySession.DurationSeconds)} " +
            $"FROM StudySessions WHERE {nameof(StudySession.StartedAtUtc)} >= ? AND {nameof(StudySession.StartedAtUtc)} < ? " +
            $"AND {nameof(StudySession.DurationSeconds)} > 0", fromUtc.Ticks, toUtc.Ticks).ConfigureAwait(false);
        var totals = new Dictionary<(DateTime Day, string GoalId), int>();
        foreach (var session in sessions)
        {
            var day = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(session.StartedAtUtc, DateTimeKind.Utc), zone).Date;
            if (day < firstDay.Date || day > lastDay.Date) continue;
            totals[(day, session.GoalId)] = totals.GetValueOrDefault((day, session.GoalId)) + session.DurationSeconds;
        }
        return totals;
    }

    // Solo cambia «por empezar»: un objetivo completado o archivado conserva su estado.
    private static void MarkGoalInProgress(SQLiteConnection connection, string goalId) =>
        connection.Execute(
            $"UPDATE {nameof(StudyGoal)} SET {nameof(StudyGoal.Status)} = ? WHERE {nameof(StudyGoal.Id)} = ? AND {nameof(StudyGoal.Status)} = ?",
            (int)GoalStatus.EnProgreso, goalId, (int)GoalStatus.PorEmpezar);

    /// <summary>Sala de estudio en curso, o <see langword="null"/> si no hay ninguna.</summary>
    public async Task<ActiveRoomSession?> GetActiveRoomSessionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<ActiveRoomSession>().FirstOrDefaultAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Crea o sustituye la sala en curso. Hay una sola fila como máximo: si había otra sala (otro
    /// <see cref="ActiveRoomSession.RoomId"/>), se borra en la misma transacción. Comparte exclusión con la restauración.
    /// </summary>
    public async Task SaveActiveRoomSessionAsync(ActiveRoomSession entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.RoomId);
        await WithAchievementsAsync(async () =>
        {
            await _database.RunInTransactionAsync(connection =>
            {
                connection.Execute(
                    $"DELETE FROM {nameof(ActiveRoomSession)} WHERE {nameof(ActiveRoomSession.RoomId)} <> ?", entry.RoomId);
                connection.InsertOrReplace(entry);
            }).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>Borra la sala en curso; si no hay ninguna, no hace nada.</summary>
    public async Task DeleteActiveRoomSessionAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        await _database.DeleteAllAsync<ActiveRoomSession>().ConfigureAwait(false);
    }

    /// <summary>
    /// Cierra la sala en curso en una transacción: registra <paramref name="session"/> si tiene duración
    /// (<see cref="StudySession.DurationSeconds"/> &gt; 0) y pone su objetivo en progreso si estaba por empezar, como
    /// <see cref="FinishActiveSessionAsync"/>, y borra la fila de la sala. Sin duración solo borra la fila.
    /// </summary>
    public async Task FinishActiveRoomSessionAsync(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        await WithAchievementsAsync(async () =>
        {
            await _database.RunInTransactionAsync(connection =>
            {
                if (session.DurationSeconds > 0)
                {
                    // Antes de insertar: si hubiera que recrear la fila de estado, la sesión nueva no cuenta como historial.
                    IncrementAchievementRevision(connection);
                    connection.Insert(session);
                    MarkGoalInProgress(connection, session.GoalId);
                }
                connection.DeleteAll<ActiveRoomSession>();
            }).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task<List<StudySession>> GetSessionsForGoalAsync(string goalId)
    {
        await InitializeAsync().ConfigureAwait(false);
        var sessions = await _database.Table<StudySession>()
            .Where(s => s.GoalId == goalId)
            .OrderByDescending(s => s.StartedAtUtc)
            .ToListAsync().ConfigureAwait(false);
        var tasks = await _database.Table<SessionTask>()
            .Where(t => t.GoalId == goalId && t.SessionId != null)
            .OrderBy(t => t.CreatedAtUtc)
            .ToListAsync().ConfigureAwait(false);
        if (tasks.Count == 0) return sessions;
        var bySession = tasks.ToLookup(t => t.SessionId, t => t.Title);
        foreach (var session in sessions) session.CompletedTasks = [.. bySession[session.Id]];
        return sessions;
    }

    /// <summary>Segundos estudiados por objetivo (sesiones terminadas), con una sola consulta agrupada.</summary>
    public async Task<Dictionary<string, int>> GetStudiedSecondsByGoalAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await QueryStudiedSecondsByGoalAsync(string.Empty).ConfigureAwait(false);
    }

    /// <summary>Segundos estudiados por objetivo en las sesiones con inicio en [<paramref name="fromUtc"/>, <paramref name="toUtc"/>).</summary>
    public async Task<Dictionary<string, int>> GetStudiedSecondsByGoalAsync(DateTime fromUtc, DateTime toUtc)
    {
        EnsureNotLocal(fromUtc, toUtc);
        await InitializeAsync().ConfigureAwait(false);
        return await QueryStudiedSecondsByGoalAsync(
            $"WHERE {nameof(StudySession.StartedAtUtc)} >= ? AND {nameof(StudySession.StartedAtUtc)} < ? ",
            fromUtc.Ticks, toUtc.Ticks).ConfigureAwait(false);
    }

    private async Task<Dictionary<string, int>> QueryStudiedSecondsByGoalAsync(string where, params object[] args)
    {
        var totals = await _database.QueryAsync<GoalStudyTotal>(
            $"SELECT {nameof(StudySession.GoalId)} AS {nameof(GoalStudyTotal.GoalId)}, " +
            $"SUM({nameof(StudySession.DurationSeconds)}) AS {nameof(GoalStudyTotal.TotalSeconds)} " +
            $"FROM StudySessions {where}GROUP BY {nameof(StudySession.GoalId)}", args).ConfigureAwait(false);
        return totals.ToDictionary(t => t.GoalId, t => t.TotalSeconds);
    }

    /// <summary>
    /// Segundos estudiados por tema en las sesiones con inicio en [<paramref name="fromUtc"/>, <paramref name="toUtc"/>),
    /// con una sola consulta agrupada. Las sesiones de objetivos borrados no cuentan.
    /// </summary>
    public async Task<Dictionary<string, int>> GetStudiedSecondsByTopicAsync(DateTime fromUtc, DateTime toUtc)
    {
        EnsureNotLocal(fromUtc, toUtc);
        await InitializeAsync().ConfigureAwait(false);
        var totals = await _database.QueryAsync<TopicStudyTotal>(
            $"SELECT g.{nameof(StudyGoal.TopicId)} AS {nameof(TopicStudyTotal.TopicId)}, " +
            $"SUM(s.{nameof(StudySession.DurationSeconds)}) AS {nameof(TopicStudyTotal.TotalSeconds)} " +
            $"FROM StudySessions s JOIN {nameof(StudyGoal)} g ON g.{nameof(StudyGoal.Id)} = s.{nameof(StudySession.GoalId)} " +
            $"WHERE s.{nameof(StudySession.StartedAtUtc)} >= ? AND s.{nameof(StudySession.StartedAtUtc)} < ? " +
            $"GROUP BY g.{nameof(StudyGoal.TopicId)}",
            fromUtc.Ticks, toUtc.Ticks).ConfigureAwait(false);
        return totals.ToDictionary(t => t.TopicId, t => t.TotalSeconds);
    }

    /// <summary>
    /// Total de segundos estudiados en las sesiones con inicio en [<paramref name="fromUtc"/>, <paramref name="toUtc"/>),
    /// con un solo <c>SUM</c>. Cuenta todas las sesiones (también las de objetivos borrados), igual que
    /// <see cref="GetSessionTimesBetweenAsync"/>; 0 si no hay ninguna.
    /// </summary>
    public async Task<int> GetStudiedSecondsTotalAsync(DateTime fromUtc, DateTime toUtc)
    {
        EnsureNotLocal(fromUtc, toUtc);
        await InitializeAsync().ConfigureAwait(false);
        return await _database.ExecuteScalarAsync<int>(
            $"SELECT COALESCE(SUM({nameof(StudySession.DurationSeconds)}), 0) FROM StudySessions " +
            $"WHERE {nameof(StudySession.StartedAtUtc)} >= ? AND {nameof(StudySession.StartedAtUtc)} < ?",
            fromUtc.Ticks, toUtc.Ticks).ConfigureAwait(false);
    }

    // Las columnas guardan ticks UTC: una hora local daría un rango desplazado. Unspecified se acepta (se asume UTC).
    private static void EnsureNotLocal(DateTime fromUtc, DateTime toUtc)
    {
        if (fromUtc.Kind == DateTimeKind.Local)
            throw new ArgumentException("La fecha debe estar en UTC.", nameof(fromUtc));
        if (toUtc.Kind == DateTimeKind.Local)
            throw new ArgumentException("La fecha debe estar en UTC.", nameof(toUtc));
    }

    public async Task<List<WeeklyGoal>> GetWeeklyGoalsAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<WeeklyGoal>().ToListAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Crea o sustituye la meta (global o del tema) y la anota en el historial como vigente desde la semana
    /// de <paramref name="monday"/>, en la misma transacción.
    /// </summary>
    public async Task SaveWeeklyGoalAsync(WeeklyGoal goal, DateTime monday)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                connection.InsertOrReplace(goal);
                RecordHistory(connection, monday, goal.Id, goal.Minutes);
                IncrementAchievementRevision(connection);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    /// <summary>
    /// Quita la meta y anota en el historial que desde la semana de <paramref name="monday"/> ya no hay meta.
    /// Si no existía, no hace nada.
    /// </summary>
    public async Task DeleteWeeklyGoalAsync(string id, DateTime monday)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _database.RunInTransactionAsync(connection =>
            {
                if (connection.Delete<WeeklyGoal>(id) == 0) return;
                RecordHistory(connection, monday, id, 0);
                IncrementAchievementRevision(connection);
            }).ConfigureAwait(false);
        }
        finally { _achievementLock.Release(); }
    }

    // Si el «lunes actual» retrocede (otra zona horaria o el reloj atrasado), las filas de semanas posteriores
    // contradirían la meta actual: se borran para que esas semanas usen la nueva.
    private static void RecordHistory(SQLiteConnection connection, DateTime monday, string goalId, int minutes)
    {
        var row = WeeklyGoalHistory.For(monday, goalId, minutes);
        connection.Execute(
            $"DELETE FROM {nameof(WeeklyGoalHistory)} WHERE {nameof(WeeklyGoalHistory.GoalId)} = ? AND {nameof(WeeklyGoalHistory.WeekStart)} > ?",
            goalId, row.WeekStart);
        connection.InsertOrReplace(row);
    }

    /// <summary>
    /// Metas vigentes en la semana de <paramref name="monday"/> según el historial: por cada meta, la fila más
    /// reciente hasta esa semana, si no se había quitado.
    /// </summary>
    public async Task<List<WeeklyGoal>> GetWeeklyGoalsForWeekAsync(DateTime monday)
    {
        await InitializeAsync().ConfigureAwait(false);
        var rows = await _database.QueryAsync<WeeklyGoalHistory>(
            $"SELECT h.* FROM {nameof(WeeklyGoalHistory)} h " +
            $"WHERE h.{nameof(WeeklyGoalHistory.WeekStart)} = (SELECT MAX(x.{nameof(WeeklyGoalHistory.WeekStart)}) " +
            $"FROM {nameof(WeeklyGoalHistory)} x WHERE x.{nameof(WeeklyGoalHistory.GoalId)} = h.{nameof(WeeklyGoalHistory.GoalId)} " +
            $"AND x.{nameof(WeeklyGoalHistory.WeekStart)} <= ?) AND h.{nameof(WeeklyGoalHistory.Minutes)} > 0",
            WeeklyGoalHistory.WeekKey(monday)).ConfigureAwait(false);
        return rows.Select(h => new WeeklyGoal { Id = h.GoalId, Minutes = h.Minutes }).ToList();
    }

    /// <summary>
    /// Inicio (UTC) de la primera sesión con duración, o <see langword="null"/> si no hay ninguna.
    /// Las sesiones de 0 s no cuentan, igual que en las estadísticas.
    /// </summary>
    public async Task<DateTime?> GetFirstSessionStartUtcAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        var ticks = await _database.ExecuteScalarAsync<long?>(
            $"SELECT MIN({nameof(StudySession.StartedAtUtc)}) FROM StudySessions " +
            $"WHERE {nameof(StudySession.DurationSeconds)} > 0").ConfigureAwait(false);
        return ticks is { } value ? new DateTime(value, DateTimeKind.Utc) : null;
    }

    /// <summary>Lunes de la semana de <paramref name="date"/> (fecha sin hora).</summary>
    public static DateTime WeekStartOf(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>
    /// Segundos de estudio y sesiones por fecha local de inicio, ambos días incluidos. Omite días sin actividad.
    /// Cada sesión cuenta entera para su día de inicio, igual que en el gráfico semanal.
    /// </summary>
    public async Task<Dictionary<DateTime, (int Seconds, int Count)>> GetDailyStudySecondsAsync(
        DateTime firstDay, DateTime lastDay, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var first = firstDay.Date;
        var last = lastDay.Date;
        if (last < first) throw new ArgumentOutOfRangeException(nameof(lastDay));

        // El desfase UTC puede llegar a ±14 h. Acotar por ticks mantiene el índice y convertir cada inicio
        // evita suponer días de 24 h o elegir una sola de las dos medianoches si se repite la hora.
        var fromUtc = DateTime.SpecifyKind(first, DateTimeKind.Utc).AddHours(-14);
        var toUtc = DateTime.SpecifyKind(last, DateTimeKind.Utc).AddDays(1).AddHours(14);
        var sessions = await GetSessionTimesBetweenAsync(fromUtc, toUtc).ConfigureAwait(false);
        var days = new Dictionary<DateTime, (int Seconds, int Count)>();
        foreach (var session in sessions)
        {
            if (session.DurationSeconds <= 0) continue;
            var start = DateTime.SpecifyKind(session.StartedAtUtc, DateTimeKind.Utc);
            var day = TimeZoneInfo.ConvertTimeFromUtc(start, zone).Date;
            if (day < first || day > last) continue;
            var total = days.GetValueOrDefault(day);
            days[day] = (checked(total.Seconds + session.DurationSeconds), total.Count + 1);
        }
        return days;
    }

    /// <summary>Inicio y duración de las sesiones con inicio en [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), sin leer las notas.</summary>
    public async Task<List<SessionTime>> GetSessionTimesBetweenAsync(DateTime fromUtc, DateTime toUtc)
    {
        EnsureNotLocal(fromUtc, toUtc);
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<SessionTime>(
            $"SELECT {nameof(StudySession.StartedAtUtc)}, {nameof(StudySession.DurationSeconds)} FROM StudySessions " +
            $"WHERE {nameof(StudySession.StartedAtUtc)} >= ? AND {nameof(StudySession.StartedAtUtc)} < ?",
            fromUtc.Ticks, toUtc.Ticks).ConfigureAwait(false);
    }

    /// <summary>Sesiones con inicio en [<paramref name="fromUtc"/>, <paramref name="toUtc"/>).</summary>
    public async Task<List<StudySession>> GetSessionsBetweenAsync(DateTime fromUtc, DateTime toUtc)
    {
        EnsureNotLocal(fromUtc, toUtc);
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<StudySession>()
            .Where(s => s.StartedAtUtc >= fromUtc && s.StartedAtUtc < toUtc)
            .ToListAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Sesiones con duración que se solapan con [<paramref name="fromUtc"/>, <paramref name="toUtc"/>): empiezan antes de
    /// <paramref name="toUtc"/> y terminan después de <paramref name="fromUtc"/> (suponiéndolas continuas desde su inicio).
    /// Solo se buscan las que empiezan como pronto <paramref name="lookback"/> antes de <paramref name="fromUtc"/> (por
    /// defecto 24 h), para aprovechar el índice de <see cref="StudySession.StartedAtUtc"/>. Sin notas ni objetivo.
    /// </summary>
    public async Task<List<SessionInterval>> GetSessionsOverlappingAsync(DateTime fromUtc, DateTime toUtc, TimeSpan? lookback = null)
    {
        EnsureNotLocal(fromUtc, toUtc);
        var window = lookback ?? TimeSpan.FromHours(24);
        if (window < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lookback), lookback, "El margen no puede ser negativo.");
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<SessionInterval>(
            $"SELECT {nameof(StudySession.Id)}, {nameof(StudySession.StartedAtUtc)}, {nameof(StudySession.DurationSeconds)} " +
            $"FROM StudySessions WHERE {nameof(StudySession.StartedAtUtc)} >= ? AND {nameof(StudySession.StartedAtUtc)} < ? " +
            $"AND {nameof(StudySession.DurationSeconds)} > 0 " +
            $"AND {nameof(StudySession.StartedAtUtc)} + {nameof(StudySession.DurationSeconds)} * {TimeSpan.TicksPerSecond} > ?",
            (fromUtc - window).Ticks, toUtc.Ticks, fromUtc.Ticks).ConfigureAwait(false);
    }

    /// <summary>Recordatorios ordenados por hora y, a igual hora, por fecha de creación.</summary>
    public async Task<List<StudyReminder>> GetRemindersAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.Table<StudyReminder>()
            .OrderBy(r => r.MinuteOfDay)
            .ThenBy(r => r.CreatedAtUtc)
            .ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Crea o sustituye el recordatorio.</summary>
    public async Task SaveReminderAsync(StudyReminder reminder)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _database.InsertOrReplaceAsync(reminder).ConfigureAwait(false);
    }

    /// <summary>Borra el recordatorio; si no existe, no hace nada.</summary>
    public async Task DeleteReminderAsync(string id)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _database.DeleteAsync<StudyReminder>(id).ConfigureAwait(false);
    }

    /// <summary>
    /// Inserta el recordatorio importado del ajuste antiguo solo si la tabla está vacía; la comprobación y la
    /// inserción van en la misma transacción. Devuelve si se insertó.
    /// </summary>
    public async Task<bool> ImportLegacyReminderAsync(StudyReminder reminder)
    {
        await InitializeAsync().ConfigureAwait(false);
        var inserted = false;
        await _database.RunInTransactionAsync(connection =>
        {
            if (connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(StudyReminder)}") > 0) return;
            connection.Insert(reminder);
            inserted = true;
        }).ConfigureAwait(false);
        return inserted;
    }

    /// <summary>
    /// Sesiones terminadas con el título del objetivo y el nombre del tema (nulos si se borraron), ordenadas por
    /// inicio, en una sola consulta.
    /// </summary>
    public async Task<List<SessionExportRow>> GetSessionsForExportAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<SessionExportRow>(
            $"SELECT s.{nameof(StudySession.StartedAtUtc)} AS {nameof(SessionExportRow.StartedAtUtc)}, " +
            $"s.{nameof(StudySession.DurationSeconds)} AS {nameof(SessionExportRow.DurationSeconds)}, " +
            $"s.{nameof(StudySession.Notes)} AS {nameof(SessionExportRow.Notes)}, " +
            $"s.{nameof(StudySession.GoalId)} AS {nameof(SessionExportRow.GoalId)}, " +
            $"g.{nameof(StudyGoal.Title)} AS {nameof(SessionExportRow.GoalTitle)}, " +
            $"t.{nameof(StudyTopic.Name)} AS {nameof(SessionExportRow.TopicName)} " +
            $"FROM StudySessions s " +
            $"LEFT JOIN {nameof(StudyGoal)} g ON g.{nameof(StudyGoal.Id)} = s.{nameof(StudySession.GoalId)} " +
            $"LEFT JOIN {nameof(StudyTopic)} t ON t.{nameof(StudyTopic.Id)} = g.{nameof(StudyGoal.TopicId)} " +
            $"ORDER BY s.{nameof(StudySession.StartedAtUtc)}, s.{nameof(StudySession.Id)}").ConfigureAwait(false);
    }

    /// <summary>
    /// Objetivos con el nombre de su tema y los segundos estudiados, en una sola consulta agrupada. Ordenados por
    /// tema (los de tema borrado, al final) y título.
    /// </summary>
    public async Task<List<GoalExportRow>> GetGoalsForExportAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<GoalExportRow>(
            $"SELECT g.{nameof(StudyGoal.Id)} AS {nameof(GoalExportRow.GoalId)}, " +
            $"g.{nameof(StudyGoal.Title)} AS {nameof(GoalExportRow.Title)}, " +
            $"t.{nameof(StudyTopic.Name)} AS {nameof(GoalExportRow.TopicName)}, " +
            $"g.{nameof(StudyGoal.Priority)} AS {nameof(GoalExportRow.Priority)}, " +
            $"g.{nameof(StudyGoal.Status)} AS {nameof(GoalExportRow.Status)}, " +
            $"g.{nameof(StudyGoal.EstimatedMinutes)} AS {nameof(GoalExportRow.EstimatedMinutes)}, " +
            $"COALESCE(SUM(s.{nameof(StudySession.DurationSeconds)}), 0) AS {nameof(GoalExportRow.StudiedSeconds)} " +
            $"FROM {nameof(StudyGoal)} g " +
            $"LEFT JOIN {nameof(StudyTopic)} t ON t.{nameof(StudyTopic.Id)} = g.{nameof(StudyGoal.TopicId)} " +
            $"LEFT JOIN StudySessions s ON s.{nameof(StudySession.GoalId)} = g.{nameof(StudyGoal.Id)} " +
            $"GROUP BY g.{nameof(StudyGoal.Id)} " +
            $"ORDER BY t.{nameof(StudyTopic.Name)} IS NULL, t.{nameof(StudyTopic.Name)}, g.{nameof(StudyGoal.Title)}, g.{nameof(StudyGoal.Id)}")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Escribe en <paramref name="destinationPath"/> una copia consistente de la BD con <c>VACUUM INTO</c>, sin
    /// cerrar la conexión. Conserva <c>PRAGMA user_version</c>. Si el destino existe, se sustituye.
    /// La copia no incluye los datos ligados a la cuenta: la cola social (<see cref="SocialOutboxEntry"/>) y la sala en
    /// curso (<see cref="ActiveRoomSession"/>). Esas tablas quedan vacías y sus filas se borran con <c>secure_delete</c>,
    /// de modo que su contenido no queda en las páginas libres del archivo.
    /// </summary>
    public async Task BackupToAsync(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var destination = Path.GetFullPath(destinationPath);
        if (string.Equals(destination, Path.GetFullPath(_databasePath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("El destino no puede ser la propia base de datos.", nameof(destinationPath));

        await InitializeAsync().ConfigureAwait(false);
        // El semáforo evita copiar mientras una restauración sustituye el archivo.
        await _initializationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => File.Delete(destination)).ConfigureAwait(false); // VACUUM INTO falla si el destino existe.
            await _database.ExecuteAsync("VACUUM INTO ?", destination).ConfigureAwait(false);
            await Task.Run(() => RemoveAccountDataFromBackup(destination)).ConfigureAwait(false);
        }
        finally { _initializationLock.Release(); }
    }

    // Vacía la cola social y la sala en curso en la copia recién escrita (conexión aparte que siempre se cierra). Si
    // falla, la copia se borra para no entregar un archivo con esos datos dentro.
    private static void RemoveAccountDataFromBackup(string path)
    {
        try
        {
            using var connection = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: true));
            connection.ExecuteScalar<int>("PRAGMA secure_delete = ON");
            connection.RunInTransaction(() =>
            {
                connection.Execute($"DELETE FROM {nameof(SocialOutboxEntry)}");
                connection.Execute($"DELETE FROM {nameof(ActiveRoomSession)}");
            });
        }
        catch
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"No se pudo borrar la copia incompleta {path}: {ex.Message}");
            }
            throw;
        }
    }

    /// <summary>
    /// Abre <paramref name="path"/> en solo lectura (en una conexión aparte que siempre se cierra) y comprueba que
    /// sea una copia de StudyFlow restaurable: SQLite íntegro (<c>PRAGMA quick_check</c>), con las tablas de temas,
    /// objetivos y sesiones y con <c>user_version</c> &lt;= <see cref="SchemaVersion"/> (0 = BD anterior al versionado).
    /// </summary>
    /// <exception cref="InvalidBackupException">El archivo no es válido; el motivo está en <see cref="InvalidBackupException.Reason"/>.
    /// Un archivo inexistente cuenta como <see cref="InvalidBackupReason.NotSqlite"/>.</exception>
    public static Task<BackupInfo> InspectBackupAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Task.Run(() => InspectBackup(path));
    }

    private static BackupInfo InspectBackup(string path)
    {
        if (!File.Exists(path)) throw new InvalidBackupException(InvalidBackupReason.NotSqlite);
        try
        {
            using var connection = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadOnly, storeDateTimeAsTicks: true));
            if (!string.Equals(connection.ExecuteScalar<string>("PRAGMA quick_check"), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidBackupException(InvalidBackupReason.NotSqlite);

            var tables = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN (?, ?, ?)",
                RequiredTables[0], RequiredTables[1], RequiredTables[2]);
            if (tables != RequiredTables.Length) throw new InvalidBackupException(InvalidBackupReason.NotStudyFlow);

            var version = connection.ExecuteScalar<int>("PRAGMA user_version");
            if (version > SchemaVersion) throw new InvalidBackupException(InvalidBackupReason.NewerVersion);
            if (version < 0) throw new InvalidBackupException(InvalidBackupReason.NotStudyFlow);

            return new BackupInfo(
                version,
                connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(StudyTopic)}"),
                connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {nameof(StudyGoal)}"),
                connection.ExecuteScalar<int>("SELECT COUNT(*) FROM StudySessions"));
        }
        catch (SQLiteException ex)
        {
            throw new InvalidBackupException(InvalidBackupReason.NotSqlite, ex);
        }
    }

    /// <summary>
    /// Sustituye todos los datos por los de la copia de <paramref name="sourcePath"/>, migrada a <see cref="SchemaVersion"/>.
    /// <para>
    /// El origen se copia a un archivo temporal propio, que se valida con <see cref="InspectBackupAsync"/> y se prepara
    /// en una conexión aparte: migración, tablas que falten, sin vistas ni triggers ajenos y sin la sesión en curso
    /// (<see cref="ActiveStudySession"/>), porque una sesión empezada en otro momento no se puede reanudar con sentido,
    /// y sin la cola social (<see cref="SocialOutboxEntry"/>) ni la sala en curso (<see cref="ActiveRoomSession"/>),
    /// que están ligadas a la cuenta: tras restaurar quedan vacías.
    /// Después su contenido se vuelca con la API de backup de SQLite sobre la conexión abierta de la app, que nunca se
    /// cierra ni cambia de archivo. Durante el volcado, las operaciones nuevas esperan; todas ven los datos anteriores
    /// o los nuevos completos, nunca una mezcla.
    /// </para>
    /// <para>
    /// El volcado es una única transacción de escritura en la BD de la app: si falla, SQLite la deshace y los datos
    /// actuales quedan intactos; la excepción se relanza y <see cref="DataGeneration"/> no cambia.
    /// </para>
    /// <para>
    /// Las escrituras de sesiones, metas, asociaciones, perfil, logros, el encolado social y la sala en curso comparten exclusión con la restauración.
    /// Las escrituras de recordatorios ya en marcha conservan el límite previo: podrían fallar con SQLITE_BUSY
    /// o confirmar después del volcado. El flujo de restauración no permite una sesión iniciada.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidBackupException">La copia no es válida o no se puede migrar; la BD actual no se modifica.</exception>
    public async Task RestoreFromAsync(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        await InitializeAsync().ConfigureAwait(false);
        var staging = $"{_databasePath}{RestoreFileMarker}{Guid.NewGuid():N}";
        try
        {
            // Se valida y prepara una copia propia: el original no se modifica y no puede cambiar entretanto.
            await Task.Run(() => File.Copy(sourcePath, staging, overwrite: true)).ConfigureAwait(false);
            await InspectBackupAsync(staging).ConfigureAwait(false);
            using var source = await Task.Run(() => PrepareRestoreSource(staging)).ConfigureAwait(false);

            await _achievementLock.WaitAsync().ConfigureAwait(false);
            await _initializationLock.WaitAsync().ConfigureAwait(false);
            // Mientras dura el volcado, las operaciones nuevas esperan en InitializeAsync: si siguieran leyendo sin
            // pausa, siempre habría una lectura abierta y el volcado no conseguiría el bloqueo de escritura. Las que
            // ya estaban en marcha terminan con los datos anteriores o esperan al bloqueo y ven los nuevos.
            _initialized = false;
            try
            {
                await Task.Run(() => CopyIntoLiveDatabase(source)).ConfigureAwait(false);
                Interlocked.Increment(ref _dataGeneration);
            }
            finally
            {
                // La BD ya estaba inicializada y queda en la versión actual tanto si el volcado termina como si se deshace.
                _initialized = true;
                _initializationLock.Release();
                _achievementLock.Release();
            }
        }
        finally
        {
            await Task.Run(() => DeleteRestoreFiles(Path.GetFileName(staging) + "*")).ConfigureAwait(false);
        }
    }

    // Temporales de restauración, junto a la BD: «studyflow.db3.restore-<guid>» y sus -journal/-wal/-shm.
    private const string RestoreFileMarker = ".restore-";

    // Abre la copia temporal y la deja lista para volcarla. Los fallos de SQLite aquí son de la copia, no de la app.
    private static SQLiteConnection PrepareRestoreSource(string path)
    {
        var connection = new SQLiteConnection(new SQLiteConnectionString(path, SQLiteOpenFlags.ReadWrite, storeDateTimeAsTicks: true));
        try
        {
            // Los triggers y vistas no son de StudyFlow: podrían ejecutar código al migrar o al usar la app, o usar el
            // nombre de una tabla del modelo e impedir crearla. Se quitan antes de migrar. Los nombres vienen del
            // archivo y no se pueden parametrizar: se escapan como identificadores.
            foreach (var item in connection.Query<SchemaObject>(
                "SELECT type AS Type, name AS Name FROM sqlite_master WHERE type IN ('trigger', 'view')"))
                connection.Execute($"DROP {(item.Type == "view" ? "VIEW" : "TRIGGER")} IF EXISTS \"{item.Name.Replace("\"", "\"\"")}\"");

            connection.RunInTransaction(() =>
            {
                var version = connection.ExecuteScalar<int>("PRAGMA user_version");
                if (version < SchemaVersion) Migrate(connection, version);
                // Idempotente: completa las copias a las que les falte alguna tabla o columna del modelo actual.
                connection.CreateTables(CreateFlags.None, typeof(StudyTopic), typeof(StudyGoal), typeof(StudySession),
                    typeof(ActiveStudySession), typeof(WeeklyGoal), typeof(WeeklyGoalHistory), typeof(StudyReminder),
                    typeof(AchievementUnlock), typeof(LocalProfile), typeof(FeaturedAchievement), typeof(AchievementEvaluationState),
                    typeof(SocialOutboxEntry), typeof(ActiveRoomSession), typeof(SessionTask), typeof(StudyBlock),
                    typeof(CustomAchievement));
                NormalizeRestoredAchievements(connection);
                connection.Execute($"DELETE FROM {nameof(ActiveStudySession)}");
                // La cola social y la sala en curso están ligadas a la cuenta y al momento: restaurar una copia las deja vacías.
                connection.Execute($"DELETE FROM {nameof(SocialOutboxEntry)}");
                connection.Execute($"DELETE FROM {nameof(ActiveRoomSession)}");
                connection.Execute($"PRAGMA user_version = {SchemaVersion}");
            });
            // El volcado copia la cabecera: la copia no debe arrastrar el modo WAL a la BD de la app.
            connection.ExecuteScalar<string>("PRAGMA journal_mode = DELETE");
            if (!string.Equals(connection.ExecuteScalar<string>("PRAGMA quick_check"), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidBackupException(InvalidBackupReason.NotSqlite);
            return connection;
        }
        catch (SQLiteException ex)
        {
            connection.Dispose();
            throw new InvalidBackupException(InvalidBackupReason.NotStudyFlow, ex);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // Vuelca la copia preparada sobre el archivo de la BD con sqlite3_backup: una sola transacción de escritura en el
    // destino (si falla, SQLite la deshace). El destino es una conexión propia al mismo archivo, no la del pool:
    // sqlite-net no bloquea esa conexión (SkipLock con FullMutex) y SQLite prohíbe usar la conexión destino durante
    // el volcado. Los bloqueos de archivo de SQLite coordinan ambas conexiones, y la del pool, que nunca se cierra,
    // ve el contenido nuevo en su siguiente lectura. Requiere tener _initializationLock.
    private void CopyIntoLiveDatabase(SQLiteConnection source)
    {
        using var destination = new SQLiteConnection(new SQLiteConnectionString(
            _databasePath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.FullMutex, storeDateTimeAsTicks: true))
        { BusyTimeout = RestoreBusyTimeout };

        var backup = SQLitePCL.raw.sqlite3_backup_init(destination.Handle, "main", source.Handle, "main");
        if (backup is null || backup.IsInvalid)
            throw SQLiteException.New((SQLite3.Result)SQLitePCL.raw.sqlite3_errcode(destination.Handle), ErrorMessage(destination));
        // Con -1 copia todo en un paso; el gestor de espera (BusyTimeout) aguarda a que terminen las lecturas en curso.
        SQLite3.Result step, finish;
        try { step = (SQLite3.Result)SQLitePCL.raw.sqlite3_backup_step(backup, -1); }
        finally { finish = (SQLite3.Result)SQLitePCL.raw.sqlite3_backup_finish(backup); }
        if (step != SQLite3.Result.Done)
            throw SQLiteException.New(step, ErrorMessage(destination));
        if (finish != SQLite3.Result.OK)
            throw SQLiteException.New(finish, ErrorMessage(destination));
    }

    private static readonly TimeSpan RestoreBusyTimeout = TimeSpan.FromSeconds(10);

    private static string ErrorMessage(SQLiteConnection connection) =>
        SQLitePCL.raw.sqlite3_errmsg(connection.Handle).utf8_to_string();

    // Limpieza best effort: un temporal que no se pueda borrar no debe hacer fallar una restauración correcta ni tapar
    // la excepción de una fallida; se vuelve a intentar al inicializar. DBManager no tiene logger: se anota en Debug.
    private void DeleteRestoreFiles(string fileNamePattern)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_databasePath))!;
            foreach (var file in Directory.EnumerateFiles(directory, fileNamePattern))
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"No se pudo borrar el temporal de restauración {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"No se pudieron buscar los temporales de restauración: {ex.Message}");
        }
    }

    private sealed class SchemaObject
    {
        public string Type { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }

    private const string IncrementRevisionSql =
        $"UPDATE {nameof(AchievementEvaluationState)} SET {nameof(AchievementEvaluationState.DataRevision)} = " +
        $"{nameof(AchievementEvaluationState.DataRevision)} + 1 WHERE {nameof(AchievementEvaluationState.Id)} = 1";

    // Requiere una transacción abierta. Si falta la fila única, se recrea y se vuelve a contar el cambio.
    private static void IncrementAchievementRevision(SQLiteConnection connection)
    {
        if (connection.Execute(IncrementRevisionSql) > 0) return;
        EnsureAchievementState(connection);
        if (connection.Execute(IncrementRevisionSql) == 0)
            throw new InvalidOperationException("No se pudo registrar el cambio para la evaluación de logros.");
    }

    // Crea la fila única del estado si falta (INSERT OR IGNORE: nunca pisa la existente). Sin sesiones válidas
    // (más de 0 s) el catálogo actual queda ya incorporado; con ellas queda en 0 y la primera evaluación las
    // reconoce como históricas, sin celebración.
    private static void EnsureAchievementState(SQLiteConnection connection) =>
        connection.Execute(
            $"INSERT OR IGNORE INTO {nameof(AchievementEvaluationState)} ({nameof(AchievementEvaluationState.Id)}, " +
            $"{nameof(AchievementEvaluationState.CatalogVersion)}, {nameof(AchievementEvaluationState.DataRevision)}, " +
            $"{nameof(AchievementEvaluationState.ProcessedRevision)}) " +
            $"SELECT 1, CASE WHEN EXISTS (SELECT 1 FROM StudySessions WHERE {nameof(StudySession.DurationSeconds)} > 0) " +
            "THEN 0 ELSE ? END, 0, -1",
            AchievementCatalog.Version);

    // Requiere una transacción abierta.
    private static AchievementEvaluationState GetAchievementState(SQLiteConnection connection)
    {
        if (connection.Find<AchievementEvaluationState>(1) is { } state) return state;
        EnsureAchievementState(connection);
        return connection.Find<AchievementEvaluationState>(1)
            ?? throw new InvalidOperationException("No se pudo crear el estado de evaluación de logros.");
    }

    // El mismo cerrojo protege la generación y las operaciones de logros frente al volcado de una copia.
    private async Task<T> WithAchievementsAsync<T>(Func<Task<T>> action)
    {
        await InitializeAsync().ConfigureAwait(false);
        await _achievementLock.WaitAsync().ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { _achievementLock.Release(); }
    }

    public Task<AchievementEvaluationState> GetAchievementEvaluationStateAsync() => WithAchievementsAsync(async () =>
    {
        if (await _database.FindAsync<AchievementEvaluationState>(1).ConfigureAwait(false) is { } state) return state;
        // Fila única ausente (BD dañada o manipulada): se recrea en vez de devolver null.
        AchievementEvaluationState? created = null;
        await _database.RunInTransactionAsync(connection => created = GetAchievementState(connection)).ConfigureAwait(false);
        return created!;
    });

    public Task<AchievementSnapshot> GetAchievementSnapshotAsync() => WithAchievementsAsync(async () =>
    {
        AchievementSnapshot? result = null;
        await _database.RunInTransactionAsync(connection =>
        {
            var state = GetAchievementState(connection);
            var sessions =connection.Query<AchievementSession>(
                "SELECT s.StartedAtUtc, s.DurationSeconds, g.TopicId FROM StudySessions s LEFT JOIN StudyGoal g ON g.Id = s.GoalId");
            var topics = connection.Table<StudyTopic>().ToList().ToDictionary(t => t.Id, t => t.Name, StringComparer.Ordinal);
            var custom = connection.Table<CustomAchievement>().OrderBy(c => c.CreatedAtUtc).ToList()
                .Select(c => new CustomAchievementProgress(c, c.TopicId is null ? null : topics.GetValueOrDefault(c.TopicId))).ToArray();
            result = new AchievementSnapshot(state.DataRevision, DataGeneration, state.CatalogVersion, sessions,
                connection.Table<WeeklyGoalHistory>().ToList(), topics.Keys.ToArray(), custom);
        }).ConfigureAwait(false);
        return result!;
    });

    public Task<List<AchievementUnlock>> GetAchievementUnlocksAsync() => WithAchievementsAsync(() =>
        _database.Table<AchievementUnlock>().ToListAsync());

    // Si falta la fila única, el perfil vacío equivale a ella; SaveLocalProfileAsync la crea al guardar.
    public Task<LocalProfile> GetLocalProfileAsync() => WithAchievementsAsync(async () =>
        await _database.FindAsync<LocalProfile>(1).ConfigureAwait(false) ?? new LocalProfile());

    public Task<List<FeaturedAchievement>> GetFeaturedAchievementsAsync() => WithAchievementsAsync(() =>
        _database.Table<FeaturedAchievement>().OrderBy(f => f.Position).ToListAsync());

    public async Task SaveLocalProfileAsync(LocalProfile profile, int? expectedGeneration = null)
    {
        var alias = LocalProfile.NormalizeAlias(profile.Alias);
        await WithAchievementsAsync(async () =>
        {
            EnsureGeneration(expectedGeneration);
            return await _database.InsertOrReplaceAsync(new LocalProfile { Alias = alias }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task SaveFeaturedAchievementsAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null)
    {
        var ids = achievementIds.ToArray();
        if (ids.Length > 3 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || ids.Any(id => !AchievementCatalog.IsKnown(id)))
            throw new ArgumentException(AppResources.DBManager_FeaturedInvalid, nameof(achievementIds));
        await WithAchievementsAsync(async () =>
        {
            EnsureGeneration(expectedGeneration);
            await _database.RunInTransactionAsync(connection =>
            {
                var unlocked = connection.Table<AchievementUnlock>().ToList().Select(u => u.AchievementId).ToHashSet(StringComparer.Ordinal);
                if (ids.Any(id => !unlocked.Contains(id))) throw new ArgumentException(AppResources.DBManager_FeaturedLocked, nameof(achievementIds));
                connection.DeleteAll<FeaturedAchievement>();
                for (var position = 0; position < ids.Length; position++)
                    connection.Insert(new FeaturedAchievement { Position = position, AchievementId = ids[position] });
            }).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    private void EnsureGeneration(int? generation)
    {
        if (generation is { } expected && expected != DataGeneration)
            throw new InvalidOperationException("Los datos han cambiado tras restaurar una copia. Vuelve a abrir el perfil.");
    }

    /// <param name="customUnlocks">Identificadores de los logros propios que se acaban de cumplir.</param>
    public Task<bool> CommitAchievementEvaluationAsync(long expectedRevision, int expectedGeneration,
        IReadOnlyList<AchievementUnlock> candidates, IReadOnlyList<string>? customUnlocks = null, DateTime customUnlockedAtUtc = default) => WithAchievementsAsync(async () =>
    {
        var committed = false;
        await _database.RunInTransactionAsync(connection =>
        {
            var state = GetAchievementState(connection);
            if (expectedGeneration != DataGeneration || state.DataRevision != expectedRevision) return;
            foreach (var candidate in candidates)
            {
                if (!AchievementCatalog.IsKnown(candidate.AchievementId)) throw new ArgumentException("Logro desconocido.", nameof(candidates));
                connection.Insert(candidate, "OR IGNORE");
            }
            foreach (var id in customUnlocks ?? [])
                connection.Execute(
                    $"UPDATE {nameof(CustomAchievement)} SET {nameof(CustomAchievement.UnlockedAtUtc)} = ? " +
                    $"WHERE {nameof(CustomAchievement.Id)} = ? AND {nameof(CustomAchievement.UnlockedAtUtc)} IS NULL", customUnlockedAtUtc, id);
            state.CatalogVersion = AchievementCatalog.Version;
            state.ProcessedRevision = expectedRevision;
            if (connection.Update(state) == 0)
                throw new InvalidOperationException("No se pudo guardar el estado de evaluación de logros.");
            committed = true;
        }).ConfigureAwait(false);
        return committed;
    });

    public Task<CelebrationBatch> ClaimAchievementCelebrationsAsync() => WithAchievementsAsync(async () =>
    {
        var ids = new List<string>();
        var custom = new List<CustomCelebration>();
        await _database.RunInTransactionAsync(connection =>
        {
            // Una nueva sesión puede empezar entre la comprobación de la pantalla y esta transacción.
            if (connection.Find<ActiveStudySession>(ActiveStudySession.SingletonId) is not null) return;
            // Con una sala de estudio en curso tampoco: la celebración espera a que termine, como con una sesión local.
            if (connection.Table<ActiveRoomSession>().Count() > 0) return;
            foreach (var unlock in connection.Table<AchievementUnlock>().Where(u => !u.CelebrationConsumed).ToList())
            {
                if (!unlock.IsHistorical && AchievementCatalog.IsKnown(unlock.AchievementId)) ids.Add(unlock.AchievementId);
                unlock.CelebrationConsumed = true;
                connection.Update(unlock);
            }
            foreach (var achievement in connection.Table<CustomAchievement>().Where(c => c.UnlockedAtUtc != null && !c.CelebrationConsumed).ToList())
            {
                custom.Add(new(achievement.Id, achievement.Name, achievement.Symbol));
                achievement.CelebrationConsumed = true;
                connection.Update(achievement);
            }
        }).ConfigureAwait(false);
        return new CelebrationBatch(DataGeneration, ids, custom);
    });

    public Task<CustomAchievement?> GetCustomAchievementAsync(string id) => WithAchievementsAsync(async () =>
        (CustomAchievement?)await _database.FindAsync<CustomAchievement>(id).ConfigureAwait(false));

    /// <summary>Crea un logro propio pendiente, salvo que ya haya <see cref="CustomAchievement.MaxPending"/>.</summary>
    public Task<CustomAchievementSaveResult> CreateCustomAchievementAsync(CustomAchievement achievement)
    {
        EnsureValidCustomAchievement(achievement);
        return WithAchievementsAsync(async () =>
        {
            var result = CustomAchievementSaveResult.LimitReached;
            await _database.RunInTransactionAsync(connection =>
            {
                if (connection.Table<CustomAchievement>().Count(c => c.UnlockedAtUtc == null) >= CustomAchievement.MaxPending) return;
                connection.Insert(new CustomAchievement
                {
                    Id = achievement.Id, Name = achievement.Name, Family = achievement.Family, Target = achievement.Target,
                    TopicId = achievement.TopicId, Icon = achievement.Icon, CreatedAtUtc = achievement.CreatedAtUtc
                });
                IncrementAchievementRevision(connection);
                result = CustomAchievementSaveResult.Saved;
            }).ConfigureAwait(false);
            return result;
        });
    }

    /// <summary>Cambia nombre, familia, cifra, tema e icono de un logro propio pendiente. Conserva la fecha de creación guardada.</summary>
    public Task<CustomAchievementSaveResult> UpdateCustomAchievementAsync(CustomAchievement achievement)
    {
        EnsureValidCustomAchievement(achievement);
        return WithAchievementsAsync(async () =>
        {
            var result = CustomAchievementSaveResult.NotFound;
            await _database.RunInTransactionAsync(connection =>
            {
                if (connection.Find<CustomAchievement>(achievement.Id) is not { } current) return;
                result = CustomAchievementSaveResult.AlreadyUnlocked;
                if (current.IsUnlocked) return;
                current.Name = achievement.Name;
                current.Family = achievement.Family;
                current.Target = achievement.Target;
                current.TopicId = achievement.TopicId;
                current.Icon = achievement.Icon;
                connection.Update(current);
                IncrementAchievementRevision(connection);
                result = CustomAchievementSaveResult.Saved;
            }).ConfigureAwait(false);
            return result;
        });
    }

    public Task DeleteCustomAchievementAsync(string id) => WithAchievementsAsync(async () =>
    {
        await _database.RunInTransactionAsync(connection =>
        {
            connection.Delete<CustomAchievement>(id);
            IncrementAchievementRevision(connection);
        }).ConfigureAwait(false);
        return true;
    });

    private static void EnsureValidCustomAchievement(CustomAchievement achievement)
    {
        achievement.Name = CustomAchievement.NormalizeName(achievement.Name);
        if (!achievement.IsValid()) throw new ArgumentException("Nombre, familia o cifra no válidos.", nameof(achievement));
    }

    // Una copia manipulada puede traer filas imposibles. Primero se borran en SQL las que no se podrían ni leer (tipos y
    // fechas fuera de rango); después, las que no cumplen las reglas del modelo.
    private static void NormalizeRestoredCustomAchievements(SQLiteConnection connection)
    {
        const string Created = nameof(CustomAchievement.CreatedAtUtc), Unlocked = nameof(CustomAchievement.UnlockedAtUtc);
        connection.Execute(
            $"DELETE FROM {nameof(CustomAchievement)} WHERE typeof({nameof(CustomAchievement.Id)}) <> 'text' " +
            $"OR {nameof(CustomAchievement.Id)} = '' OR typeof({nameof(CustomAchievement.Name)}) <> 'text' " +
            $"OR typeof({nameof(CustomAchievement.Family)}) <> 'integer' OR typeof({nameof(CustomAchievement.Target)}) <> 'integer' " +
            $"OR {nameof(CustomAchievement.Target)} NOT BETWEEN 1 AND ? " +
            $"OR typeof({Created}) <> 'integer' OR {Created} NOT BETWEEN 1 AND ? " +
            $"OR typeof({Unlocked}) NOT IN ('integer', 'null') OR ({Unlocked} IS NOT NULL AND {Unlocked} NOT BETWEEN 1 AND ?)",
            int.MaxValue, DateTime.MaxValue.Ticks, DateTime.MaxValue.Ticks);
        // Un icono ilegible no invalida el logro: vuelve al de su familia.
        connection.Execute($"UPDATE {nameof(CustomAchievement)} SET {nameof(CustomAchievement.Icon)} = 0 " +
            $"WHERE typeof({nameof(CustomAchievement.Icon)}) <> 'integer' OR {nameof(CustomAchievement.Icon)} NOT BETWEEN 0 AND ?", int.MaxValue);
        foreach (var achievement in connection.Table<CustomAchievement>().ToList())
        {
            var name = achievement.Name;
            achievement.Name = CustomAchievement.NormalizeName(name);
            if (!achievement.IsValid()) connection.Delete(achievement);
            else if (achievement.Name != name) connection.Update(achievement);
        }
    }

    private static void NormalizeRestoredAchievements(SQLiteConnection connection)
    {
        NormalizeRestoredCustomAchievements(connection);
        var profile = connection.Find<LocalProfile>(1) ?? new LocalProfile();
        profile.Alias = LocalProfile.NormalizeAlias(profile.Alias, truncate: true);
        connection.DeleteAll<LocalProfile>();
        connection.Insert(profile);
        // Una copia sin fila de estado y sin sesiones válidas no tiene historial que reconocer.
        var state = GetAchievementState(connection);
        if (state.DataRevision < 0 || state.ProcessedRevision > state.DataRevision)
        {
            state.DataRevision = 0;
            state.ProcessedRevision = -1;
        }
        connection.DeleteAll<AchievementEvaluationState>();
        connection.Insert(state);
        var unlocked = connection.Table<AchievementUnlock>().ToList().Where(u => AchievementCatalog.IsKnown(u.AchievementId))
            .Select(u => u.AchievementId).ToHashSet(StringComparer.Ordinal);
        var featured = connection.Table<FeaturedAchievement>().ToList()
            .Where(f => f.Position is >= 0 and <= 2 && unlocked.Contains(f.AchievementId))
            .OrderBy(f => f.Position).DistinctBy(f => f.AchievementId).Take(3).ToArray();
        connection.DeleteAll<FeaturedAchievement>();
        for (var i = 0; i < featured.Length; i++)
            connection.Insert(new FeaturedAchievement { Position = i, AchievementId = featured[i].AchievementId });
    }

    /// <summary>
    /// Encola la operación social. Hay una sola fila por <see cref="SocialOutboxEntry.PostId"/>: si ya había una
    /// pendiente (publicar o retirar), se sustituye entera, con sus intentos y su último error, y pasa al final de la
    /// cola. Comparte exclusión con la restauración: una operación encolada antes de restaurar no sobrevive a ella.
    /// </summary>
    public async Task EnqueueSocialAsync(SocialOutboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.PostId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.AccountId);
        await WithAchievementsAsync(async () =>
        {
            // INSERT OR REPLACE borra la fila anterior e inserta otra con un rowid nuevo: el desempate del orden.
            await _database.InsertOrReplaceAsync(entry).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    /// <summary>Operaciones pendientes de la cuenta, en orden de encolado (<see cref="SocialOutboxEntry.EnqueuedAtUtc"/> y, a igualdad, orden de inserción).</summary>
    public async Task<List<SocialOutboxEntry>> GetSocialOutboxAsync(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        await InitializeAsync().ConfigureAwait(false);
        return await _database.QueryAsync<SocialOutboxEntry>(
            $"SELECT * FROM {nameof(SocialOutboxEntry)} WHERE {nameof(SocialOutboxEntry.AccountId)} = ? " +
            $"ORDER BY {nameof(SocialOutboxEntry.EnqueuedAtUtc)}, rowid", accountId).ConfigureAwait(false);
    }

    /// <summary>Quita la operación de la cola (enviada o descartada); si no existe, no hace nada.</summary>
    public async Task RemoveSocialOutboxAsync(string postId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);
        await InitializeAsync().ConfigureAwait(false);
        await _database.DeleteAsync<SocialOutboxEntry>(postId).ConfigureAwait(false);
    }

    /// <summary>
    /// Anota un intento fallido: suma 1 a <see cref="SocialOutboxEntry.Attempts"/> y guarda <paramref name="error"/>
    /// (recortado a <see cref="SocialOutboxEntry.LastErrorMaxLength"/>) en una sola sentencia. Si no existe, no hace nada.
    /// </summary>
    public async Task MarkSocialOutboxFailedAsync(string postId, string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);
        await InitializeAsync().ConfigureAwait(false);
        await _database.ExecuteAsync(
            $"UPDATE {nameof(SocialOutboxEntry)} SET {nameof(SocialOutboxEntry.Attempts)} = {nameof(SocialOutboxEntry.Attempts)} + 1, " +
            $"{nameof(SocialOutboxEntry.LastError)} = ? WHERE {nameof(SocialOutboxEntry.PostId)} = ?",
            TrimOutboxError(error), postId).ConfigureAwait(false);
    }

    /// <summary>
    /// Anota el último error sin sumar intento (fallo general, no atribuible a la operación), recortado a
    /// <see cref="SocialOutboxEntry.LastErrorMaxLength"/>. Si no existe, no hace nada.
    /// </summary>
    public async Task SetSocialOutboxLastErrorAsync(string postId, string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postId);
        await InitializeAsync().ConfigureAwait(false);
        await _database.ExecuteAsync(
            $"UPDATE {nameof(SocialOutboxEntry)} SET {nameof(SocialOutboxEntry.LastError)} = ? WHERE {nameof(SocialOutboxEntry.PostId)} = ?",
            TrimOutboxError(error), postId).ConfigureAwait(false);
    }

    private static string? TrimOutboxError(string? error) =>
        error is { Length: > SocialOutboxEntry.LastErrorMaxLength } ? error[..SocialOutboxEntry.LastErrorMaxLength] : error;

    /// <summary>Descarta las operaciones de cualquier otra cuenta (al iniciar sesión o cambiar de cuenta).</summary>
    public async Task DeleteSocialOutboxExceptAsync(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        await InitializeAsync().ConfigureAwait(false);
        await _database.ExecuteAsync(
            $"DELETE FROM {nameof(SocialOutboxEntry)} WHERE {nameof(SocialOutboxEntry.AccountId)} <> ?",
            accountId).ConfigureAwait(false);
    }

    /// <summary>Vacía la cola entera (al cerrar sesión o eliminar la cuenta).</summary>
    public async Task ClearSocialOutboxAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        await _database.DeleteAllAsync<SocialOutboxEntry>().ConfigureAwait(false);
    }

    public Task CloseAsync() => _database.CloseAsync();
}
