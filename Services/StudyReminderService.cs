using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>
/// Recordatorios de estudio semanales: los guarda en SQLite y mantiene sincronizados los avisos del sistema.
/// Singleton: serializa las operaciones y recuerda con qué permiso de alarmas exactas se programó.
/// </summary>
/// <remarks>
/// Sin <c>ConfigureAwait(false)</c> en los caminos que llegan a <see cref="IStudyReminderPlatformService.ScheduleAsync"/>
/// con <c>requestPermission: true</c>: la petición del permiso de notificaciones debe ejecutarse en el hilo principal,
/// desde el que llama el ViewModel.
/// </remarks>
public sealed class StudyReminderService(IStudyReminderPlatformService platform, DBManager db, IPreferences preferences,
    TimeProvider time, ILogger<StudyReminderService> logger)
{
    public const int MaxReminders = 6;
    /// <summary>Claves del recordatorio diario anterior (en <see cref="IPreferences"/>); se migran y se borran.</summary>
    public const string LegacyEnabledKey = "study_reminder_enabled";
    public const string LegacyTimeKey = "study_reminder_time";
    private static readonly TimeSpan LegacyDefaultTime = new(20, 0, 0);

    /// <summary>«Puedes tener hasta 6 recordatorios.»: mensaje de la excepción al pasar de <see cref="MaxReminders"/>.</summary>
    public static string LimitMessage => string.Format(CultureInfo.CurrentCulture, AppResources.StudyReminder_LimitReached, MaxReminders);

    private static readonly DayOfWeek[] WeekOrder =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    ];

    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _migrated;
    // Valor de CanRemindOnTime con el que se programó por última vez: decide si hay que reprogramar.
    private volatile StrongBox<bool>? _scheduledOnTime;
    // Valor que ya conocen las pantallas: decide si se lanza CanRemindOnTimeChanged (solo lo cambia RefreshIfOnTimeChangedAsync).
    private volatile StrongBox<bool>? _notifiedOnTime;
    // La última programación falló (p. ej. sin permiso de notificaciones): se reintenta al recuperar el permiso.
    private volatile bool _schedulingFailed;

    public bool IsSupported => platform.IsSupported;
    public bool CanRemindOnTime => platform.CanRemindOnTime;

    /// <summary>
    /// Se lanza en el hilo principal cuando <see cref="CanRemindOnTime"/> cambia al volver a la app (p. ej. tras ir a
    /// Ajustes), aunque otro camino (el receptor del sistema) ya haya reprogramado los avisos.
    /// </summary>
    public event EventHandler? CanRemindOnTimeChanged;

    public Task RequestOnTimeRemindersAsync() => platform.RequestOnTimeRemindersAsync();

    /// <summary>
    /// Si el sistema dejará mostrar los avisos (solo comprueba, no pide permiso). En Windows, <c>true</c>.
    /// </summary>
    public Task<bool> AreNotificationsAllowedAsync() =>
        platform.IsSupported ? platform.AreNotificationsAllowedAsync() : Task.FromResult(true);

    /// <summary>Hora local actual según el <see cref="TimeProvider"/> de la app (para <see cref="GetNextOccurrence"/>).</summary>
    public DateTimeOffset GetLocalNow() => time.GetLocalNow();

    /// <summary>
    /// Recordatorios ordenados por hora. La primera vez importa el recordatorio diario anterior de
    /// <see cref="IPreferences"/> (todos los días, con su estado) y, si estaba activo, lo reprograma sin pedir permiso.
    /// </summary>
    public async Task<IReadOnlyList<StudyReminder>> GetRemindersAsync()
    {
        await _lock.WaitAsync();
        try
        {
            await EnsureMigratedAsync();
            // Las pantallas leen CanRemindOnTime al cargar: es la referencia para CanRemindOnTimeChanged.
            if (platform.IsSupported) _notifiedOnTime ??= new StrongBox<bool>(platform.CanRemindOnTime);
            return await db.GetRemindersAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Crea o modifica un recordatorio. Programa los avisos antes de guardar: si el cambio añade algún aviso activo,
    /// pide el permiso de notificaciones y, si la plataforma falla, no guarda y propaga la excepción.
    /// </summary>
    /// <exception cref="ArgumentException">Sin días o con una hora fuera de 0–1439 minutos.</exception>
    /// <exception cref="InvalidOperationException">Ya hay <see cref="MaxReminders"/>, o sin permiso de notificaciones.</exception>
    public async Task SaveAsync(StudyReminder reminder)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        if (reminder.Days == ReminderDays.None || (reminder.Days & ~ReminderDays.All) != ReminderDays.None)
            throw new ArgumentException("Elige al menos un día.", nameof(reminder));
        if (reminder.MinuteOfDay is < 0 or > 1439)
            throw new ArgumentOutOfRangeException(nameof(reminder), reminder.MinuteOfDay, "La hora del recordatorio no es válida.");

        await _lock.WaitAsync();
        try
        {
            await EnsureMigratedAsync();
            var before = await db.GetRemindersAsync();
            var index = before.FindIndex(r => r.Id == reminder.Id);
            if (index < 0 && before.Count >= MaxReminders)
                throw new InvalidOperationException(LimitMessage);

            if (reminder.CreatedAtUtc == default)
                reminder.CreatedAtUtc = index >= 0 ? before[index].CreatedAtUtc : time.GetUtcNow().UtcDateTime;
            var after = new List<StudyReminder>(before);
            if (index >= 0) after[index] = reminder;
            else after.Add(reminder);

            await ApplyAsync(before, after, () => db.SaveReminderAsync(reminder));
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Activa o desactiva un recordatorio, con las mismas reglas que <see cref="SaveAsync"/>. Si no existe, no hace nada.</summary>
    public async Task SetEnabledAsync(string id, bool enabled)
    {
        await _lock.WaitAsync();
        try
        {
            await EnsureMigratedAsync();
            var before = await db.GetRemindersAsync();
            var index = before.FindIndex(r => r.Id == id);
            if (index < 0 || before[index].IsEnabled == enabled) return;

            var updated = Copy(before[index]);
            updated.IsEnabled = enabled;
            var after = new List<StudyReminder>(before) { [index] = updated };
            await ApplyAsync(before, after, () => db.SaveReminderAsync(updated));
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Borra un recordatorio; se guarda aunque la plataforma falle al quitar sus avisos. Si no existe, no hace nada.</summary>
    public async Task DeleteAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            await EnsureMigratedAsync();
            var before = await db.GetRemindersAsync();
            if (!before.Exists(r => r.Id == id)) return;

            var after = before.FindAll(r => r.Id != id);
            await ApplyAsync(before, after, () => db.DeleteReminderAsync(id));
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Vuelve a programar todos los avisos desde SQLite sin pedir permisos. No lanza: se usa al reiniciar el
    /// dispositivo, al cambiar la hora o la zona horaria, al conceder las alarmas exactas y al volver a la app.
    /// </summary>
    /// <remarks>
    /// Como no pide permisos, todo el trabajo (SQLite y alarmas) va fuera del hilo principal para no frenar el
    /// arranque ni la vuelta a primer plano: solo comprueba permisos y usa AlarmManager / UNUserNotificationCenter,
    /// que admiten llamadas desde cualquier hilo.
    /// </remarks>
    public Task RescheduleAsync() => platform.IsSupported ? Task.Run(RescheduleCoreAsync) : Task.CompletedTask;

    private async Task RescheduleCoreAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await EnsureMigratedAsync().ConfigureAwait(false);
            await TryScheduleAsync(Expand(await db.GetRemindersAsync().ConfigureAwait(false))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron leer los recordatorios para reprogramarlos.");
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Al volver a primer plano (desde <c>App</c> en <c>Window.Resumed</c>). Reprograma los avisos si el permiso de
    /// alarmas exactas cambió desde la última programación, o si la última falló y ya se permiten las notificaciones.
    /// Lanza <see cref="CanRemindOnTimeChanged"/> si el permiso de alarmas exactas cambió desde lo último que se
    /// notificó, aunque los avisos ya se hubieran reprogramado. Sin programación previa en esta ejecución, toma el
    /// valor actual como referencia. No lanza.
    /// </summary>
    public async Task RefreshIfOnTimeChangedAsync()
    {
        if (!platform.IsSupported) return;
        bool changed;
        try
        {
            var onTime = platform.CanRemindOnTime;
            var recovered = _schedulingFailed && await platform.AreNotificationsAllowedAsync();
            var scheduled = _scheduledOnTime ??= new StrongBox<bool>(onTime);
            changed = _notifiedOnTime is { } notified && notified.Value != onTime;
            _notifiedOnTime = new StrongBox<bool>(onTime);
            if (scheduled.Value != onTime || recovered) await RescheduleAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo revisar el estado de los recordatorios al volver a la app.");
            return;
        }
        if (changed) CanRemindOnTimeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Un aviso por cada día marcado de cada recordatorio activo, sin repetidos (lunes → domingo).</summary>
    public static IReadOnlyList<ReminderOccurrence> Expand(IEnumerable<StudyReminder> reminders) =>
    [
        .. reminders
            .Where(r => r.IsEnabled)
            .SelectMany(r => WeekOrder.Where(r.IncludesDay).Select(day => new ReminderOccurrence(day, r.Time)))
            .Distinct()
    ];

    /// <summary>«Todos los días», «De lunes a viernes», «Fines de semana» o la lista corta «Lun, Mié, Vie».</summary>
    public static string FormatDays(ReminderDays days) => (days & ReminderDays.All) switch
    {
        ReminderDays.None => AppResources.StudyReminder_NoDays,
        ReminderDays.All => AppResources.StudyReminder_EveryDay,
        ReminderDays.Weekdays => AppResources.StudyReminder_Weekdays,
        ReminderDays.Weekend => AppResources.StudyReminder_Weekends,
        var some => string.Join(", ", DaysOf(some).Select(ShortName))
    };

    /// <summary>Versión para lectores de pantalla: «todos los días», «de lunes a viernes», «lunes, miércoles y viernes».</summary>
    public static string FormatDaysSpoken(ReminderDays days)
    {
        switch (days & ReminderDays.All)
        {
            case ReminderDays.None: return AppResources.StudyReminder_NoDaysSpoken;
            case ReminderDays.All: return AppResources.StudyReminder_EveryDaySpoken;
            case ReminderDays.Weekdays: return AppResources.StudyReminder_WeekdaysSpoken;
            case ReminderDays.Weekend: return AppResources.StudyReminder_WeekendsSpoken;
        }
        var names = DaysOf(days).Select(DayName).ToList();
        return names.Count == 1 ? names[0]
            : string.Format(CultureInfo.CurrentCulture, AppResources.StudyReminder_ListLast, string.Join(", ", names[..^1]), names[^1]);
    }

    /// <summary>
    /// Próximo aviso de los recordatorios activos, estrictamente posterior a <paramref name="nowLocal"/>, o
    /// <c>null</c> si no hay ninguno activo. Usa el desfase horario de <paramref name="nowLocal"/>: es para mostrarlo.
    /// </summary>
    public static DateTimeOffset? GetNextOccurrence(IEnumerable<StudyReminder> reminders, DateTimeOffset nowLocal)
    {
        var now = nowLocal.DateTime;
        DateTime? next = null;
        foreach (var occurrence in Expand(reminders))
        {
            var candidate = occurrence.NextAfter(now);
            if (next is null || candidate < next) next = candidate;
        }
        return next is { } value ? new DateTimeOffset(value, nowLocal.Offset) : null;
    }

    /// <summary>«hoy a las 20:00», «mañana a las 08:00», «el lunes a las 08:00» o, a 7 días, «el próximo lunes a las 08:00».</summary>
    public static string FormatNext(DateTimeOffset next, DateTimeOffset now)
    {
        var hour = next.ToString("HH:mm", CultureInfo.InvariantCulture);
        var culture = CultureInfo.CurrentCulture;
        return (next.Date - now.Date).Days switch
        {
            0 => string.Format(culture, AppResources.StudyReminder_NextToday, hour),
            1 => string.Format(culture, AppResources.StudyReminder_NextTomorrow, hour),
            7 => string.Format(culture, AppResources.StudyReminder_NextWeekSameDay, DayName(next.DayOfWeek), hour),
            _ => string.Format(culture, AppResources.StudyReminder_NextDay, DayName(next.DayOfWeek), hour)
        };
    }

    /// <summary>
    /// Programa primero y guarda después. Si el cambio añade avisos activos, pide permiso y propaga el fallo (no se
    /// guarda). Si solo quita o mantiene avisos, guarda aunque la plataforma falle. Si falla el guardado, intenta
    /// dejar los avisos como estaban.
    /// </summary>
    private async Task ApplyAsync(List<StudyReminder> before, List<StudyReminder> after, Func<Task> persist)
    {
        var previous = Expand(before);
        var next = Expand(after);
        if (platform.IsSupported)
        {
            if (next.Except(previous).Any())
                await ScheduleAsync(next, requestPermission: true);
            else
                await TryScheduleAsync(next);
        }

        try
        {
            await persist();
        }
        catch (Exception) when (platform.IsSupported)
        {
            await TryScheduleAsync(previous);
            throw;
        }
    }

    private async Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission)
    {
        Debug.Assert(occurrences.Count <= platform.MaxOccurrences, "La plataforma no admite tantos avisos.");
        var onTime = platform.CanRemindOnTime;
        _scheduledOnTime = new StrongBox<bool>(onTime);
        _notifiedOnTime ??= new StrongBox<bool>(onTime);
        try
        {
            if (occurrences.Count == 0)
                await platform.CancelAllAsync();
            else
                await platform.ScheduleAsync(occurrences, requestPermission);
            _schedulingFailed = false;
        }
        catch (Exception)
        {
            // La plataforma ya canceló los avisos anteriores: al recuperar el permiso hay que volver a programar.
            _schedulingFailed = true;
            throw;
        }
    }

    private async Task TryScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences)
    {
        try
        {
            await ScheduleAsync(occurrences, requestPermission: false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron programar los recordatorios de estudio.");
        }
    }

    /// <summary>
    /// Importa una sola vez el recordatorio diario de <see cref="IPreferences"/>. Las claves solo se borran si la
    /// importación termina; si la BD falla, se reintenta en la siguiente operación. Se llama con el cerrojo tomado.
    /// </summary>
    private async Task EnsureMigratedAsync()
    {
        if (_migrated) return;
        if (preferences.ContainsKey(LegacyEnabledKey) || preferences.ContainsKey(LegacyTimeKey))
        {
            var enabled = preferences.Get(LegacyEnabledKey, false);
            var legacyTime = TimeSpan.TryParse(preferences.Get(LegacyTimeKey, string.Empty), CultureInfo.InvariantCulture, out var parsed)
                ? parsed : LegacyDefaultTime;
            var legacy = new StudyReminder
            {
                Time = legacyTime,
                Days = ReminderDays.All,
                IsEnabled = enabled,
                CreatedAtUtc = time.GetUtcNow().UtcDateTime
            };
            // Si ya había recordatorios (p. ej. se cerró la app antes de borrar las claves), no se duplica.
            await db.ImportLegacyReminderAsync(legacy);
            preferences.Remove(LegacyEnabledKey);
            preferences.Remove(LegacyTimeKey);
            // Sustituye la alarma repetitiva antigua por los avisos semanales, sin pedir permiso fuera de contexto.
            if (enabled && platform.IsSupported)
                await TryScheduleAsync(Expand(await db.GetRemindersAsync()));
        }
        _migrated = true;
    }

    private static StudyReminder Copy(StudyReminder source) => new()
    {
        Id = source.Id,
        MinuteOfDay = source.MinuteOfDay,
        Days = source.Days,
        IsEnabled = source.IsEnabled,
        CreatedAtUtc = source.CreatedAtUtc
    };

    private static IEnumerable<DayOfWeek> DaysOf(ReminderDays days) =>
        WeekOrder.Where(day => (days & StudyReminder.DayFlag(day)) != ReminderDays.None);

    /// <summary>«Lun» … «Dom» (lunes = 0), de los recursos: las abreviaturas de la cultura («lu.», «mi.») no sirven.</summary>
    private static string ShortName(DayOfWeek day) => AppResources.StudyReminder_DayShortNames.Split(',')[((int)day + 6) % 7];

    /// <summary>Nombre del día en la cultura actual: «miércoles» en español, «Wednesday» en inglés.</summary>
    private static string DayName(DayOfWeek day) => CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(day);
}
