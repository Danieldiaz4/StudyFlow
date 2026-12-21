namespace StudyFlow.Helpers;

/// <summary>Notificación local prevista para un cambio de fase Pomodoro.</summary>
public sealed record PomodoroAlert(DateTimeOffset At, string Title, string Message);

/// <summary>Programa en el sistema operativo los avisos de fin de bloque de una sesión Pomodoro.</summary>
public interface IPomodoroAlertPlatformService
{
    bool IsSupported { get; }

    /// <summary>
    /// Indica si los avisos llegarán a su hora. En Android 12+ hace falta el permiso de alarmas exactas;
    /// sin él, el sistema puede retrasarlos unos minutos.
    /// </summary>
    bool CanAlertOnTime { get; }

    /// <summary>Abre los ajustes del sistema donde se concede el permiso de alarmas exactas.</summary>
    Task RequestOnTimeAlertsAsync();

    /// <summary>Avisos que se pueden programar a la vez; el resto de <see cref="ScheduleAsync"/> se ignora.</summary>
    int MaxAlerts { get; }

    /// <summary>
    /// Sustituye los avisos programados por <paramref name="alerts"/>. Con <paramref name="requestPermission"/>
    /// pide el permiso de notificaciones si falta; lanza una excepción si no está concedido.
    /// </summary>
    Task ScheduleAsync(IReadOnlyList<PomodoroAlert> alerts, bool requestPermission);

    /// <summary>Quita los avisos pendientes y el que se esté mostrando.</summary>
    Task CancelAsync();
}

public sealed class UnsupportedPomodoroAlertPlatformService : IPomodoroAlertPlatformService
{
    public bool IsSupported => false;
    public bool CanAlertOnTime => true;
    public int MaxAlerts => 0;
    public Task RequestOnTimeAlertsAsync() => Task.CompletedTask;
    public Task ScheduleAsync(IReadOnlyList<PomodoroAlert> alerts, bool requestPermission) => Task.CompletedTask;
    public Task CancelAsync() => Task.CompletedTask;
}
