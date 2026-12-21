using Foundation;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using UserNotifications;

namespace StudyFlow.Platforms.iOS.Helpers;

/// <summary>Recordatorios semanales: un <see cref="UNCalendarNotificationTrigger"/> repetido por día y hora.</summary>
public sealed class StudyReminderPlatformService : IStudyReminderPlatformService
{
    // Recordatorio diario de la versión anterior: se quita al programar o cancelar.
    private const string LegacyRequestId = "studyflow-daily-reminder";
    private const string RequestIdPrefix = "studyflow-reminder-";
    // 42 + 16 del Pomodoro = 58, por debajo del límite de 64 notificaciones pendientes de iOS.
    private const int Slots = 42;

    public bool IsSupported => true;
    public bool CanRemindOnTime => true;
    public int MaxOccurrences => Slots;
    public Task RequestOnTimeRemindersAsync() => Task.CompletedTask;

    public async Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission)
    {
        var center = UNUserNotificationCenter.Current;
        // Se quitan antes de comprobar el permiso: sin él no se mostrarían, y desactivar no debe dejar avisos vivos.
        center.RemovePendingNotificationRequests(RequestIds());
        bool granted;
        if (requestPermission)
            (granted, _) = await center.RequestAuthorizationAsync(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound);
        else
            granted = await AreNotificationsAllowedAsync();
        if (!granted)
            throw new InvalidOperationException("No se concedió permiso para enviar notificaciones.");

        for (var i = 0; i < Math.Min(occurrences.Count, Slots); i++)
        {
            var occurrence = occurrences[i];
            var content = new UNMutableNotificationContent
            {
                Title = AppResources.StudyReminderPlatform_NotificationTitle,
                Body = AppResources.StudyReminderPlatform_NotificationBody,
                Sound = UNNotificationSound.Default
            };
            // NSCalendar: Weekday 1 = domingo … 7 = sábado; DayOfWeek.Sunday = 0. La hora es la local del usuario.
            var components = new NSDateComponents
            {
                Calendar = NSCalendar.CurrentCalendar,
                Weekday = (nint)((int)occurrence.Day + 1),
                Hour = (nint)occurrence.Time.Hours,
                Minute = (nint)occurrence.Time.Minutes
            };
            var trigger = UNCalendarNotificationTrigger.CreateTrigger(components, repeats: true);
            await center.AddNotificationRequestAsync(UNNotificationRequest.FromIdentifier(RequestIdPrefix + i, content, trigger));
        }
    }

    public async Task<bool> AreNotificationsAllowedAsync() =>
        (await UNUserNotificationCenter.Current.GetNotificationSettingsAsync()).AuthorizationStatus is
            UNAuthorizationStatus.Authorized or UNAuthorizationStatus.Provisional;

    public Task CancelAllAsync()
    {
        UNUserNotificationCenter.Current.RemovePendingNotificationRequests(RequestIds());
        return Task.CompletedTask;
    }

    private static string[] RequestIds() =>
        [LegacyRequestId, .. Enumerable.Range(0, Slots).Select(i => RequestIdPrefix + i)];
}
