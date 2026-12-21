namespace StudyFlow.Helpers;

/// <summary>Un aviso semanal: el día y la hora local en que suena.</summary>
public sealed record ReminderOccurrence(DayOfWeek Day, TimeSpan Time)
{
    /// <summary>
    /// Próxima vez que suena después de <paramref name="nowLocal"/> (estrictamente posterior), en hora local.
    /// Se calcula sobre la fecha local, no sumando 7 × 24 h, para respetar los cambios de hora.
    /// </summary>
    public DateTime NextAfter(DateTime nowLocal)
    {
        var daysAhead = ((int)Day - (int)nowLocal.DayOfWeek + 7) % 7;
        var next = nowLocal.Date.AddDays(daysAhead).Add(Time);
        return next > nowLocal ? next : next.AddDays(7);
    }
}

/// <summary>Programa en el sistema operativo los recordatorios de estudio semanales.</summary>
public interface IStudyReminderPlatformService
{
    bool IsSupported { get; }

    /// <summary>
    /// Indica si los avisos llegarán a su hora. En Android 12+ hace falta el permiso de alarmas exactas;
    /// sin él, el sistema puede retrasarlos. En el resto de plataformas, siempre <c>true</c>.
    /// </summary>
    bool CanRemindOnTime { get; }

    /// <summary>Abre los ajustes del sistema donde se concede el permiso de alarmas exactas.</summary>
    Task RequestOnTimeRemindersAsync();

    /// <summary>Avisos que se pueden programar a la vez; el resto de <see cref="ScheduleAsync"/> se ignora.</summary>
    int MaxOccurrences { get; }

    /// <summary>
    /// Sustituye TODOS los avisos programados por <paramref name="occurrences"/> (también el antiguo recordatorio
    /// diario). Siempre quita primero los que hubiera; después, con <paramref name="requestPermission"/> pide el
    /// permiso de notificaciones si falta, y si no está concedido lanza <see cref="InvalidOperationException"/> sin
    /// programar nada (sin permiso no se mostrarían; así desactivar o borrar nunca deja alarmas vivas).
    /// </summary>
    Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission);

    /// <summary>Si el sistema dejará mostrar los avisos. Solo comprueba: nunca pide el permiso.</summary>
    Task<bool> AreNotificationsAllowedAsync();

    /// <summary>Quita todos los avisos programados (también el antiguo recordatorio diario).</summary>
    Task CancelAllAsync();
}

/// <summary>Respaldo para Windows: la lista se gestiona igual, pero los avisos no llegan.</summary>
public sealed class UnsupportedStudyReminderPlatformService : IStudyReminderPlatformService
{
    public bool IsSupported => false;
    public bool CanRemindOnTime => true;
    public int MaxOccurrences => 42;
    public Task RequestOnTimeRemindersAsync() => Task.CompletedTask;
    public Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission) => Task.CompletedTask;
    public Task<bool> AreNotificationsAllowedAsync() => Task.FromResult(true);
    public Task CancelAllAsync() => Task.CompletedTask;
}
