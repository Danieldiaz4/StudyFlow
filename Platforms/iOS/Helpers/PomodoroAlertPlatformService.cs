using StudyFlow.Helpers;
using UserNotifications;

namespace StudyFlow.Platforms.iOS.Helpers;

/// <summary>Avisos de fin de bloque con un <see cref="UNTimeIntervalNotificationTrigger"/> por cambio de fase.</summary>
public sealed class PomodoroAlertPlatformService : IPomodoroAlertPlatformService
{
    private const string RequestIdPrefix = "studyflow-pomodoro-";
    // Muy por debajo del límite de 64 notificaciones pendientes de iOS, compartido con el recordatorio diario.
    private const int AlertSlots = 16;

    public bool IsSupported => true;
    public bool CanAlertOnTime => true;
    public int MaxAlerts => AlertSlots;
    public Task RequestOnTimeAlertsAsync() => Task.CompletedTask;

    public async Task ScheduleAsync(IReadOnlyList<PomodoroAlert> alerts, bool requestPermission)
    {
        var center = UNUserNotificationCenter.Current;
        bool granted;
        if (requestPermission)
            (granted, _) = await center.RequestAuthorizationAsync(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound);
        else
            granted = (await center.GetNotificationSettingsAsync()).AuthorizationStatus is
                UNAuthorizationStatus.Authorized or UNAuthorizationStatus.Provisional;
        if (!granted)
            throw new InvalidOperationException("No se concedió permiso para enviar notificaciones.");

        center.RemovePendingNotificationRequests(RequestIds());
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < Math.Min(alerts.Count, AlertSlots); i++)
        {
            var alert = alerts[i];
            var content = new UNMutableNotificationContent
            {
                Title = alert.Title,
                Body = alert.Message,
                Sound = UNNotificationSound.Default
            };
            var seconds = Math.Max(1, (alert.At - now).TotalSeconds);
            var trigger = UNTimeIntervalNotificationTrigger.CreateTrigger(seconds, repeats: false);
            await center.AddNotificationRequestAsync(UNNotificationRequest.FromIdentifier(RequestIdPrefix + i, content, trigger));
        }
    }

    public Task CancelAsync()
    {
        var ids = RequestIds();
        UNUserNotificationCenter.Current.RemovePendingNotificationRequests(ids);
        UNUserNotificationCenter.Current.RemoveDeliveredNotifications(ids);
        return Task.CompletedTask;
    }

    private static string[] RequestIds() => [.. Enumerable.Range(0, AlertSlots).Select(i => RequestIdPrefix + i)];
}
