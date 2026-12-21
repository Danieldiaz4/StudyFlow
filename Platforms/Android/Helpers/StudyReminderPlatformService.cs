using Android.App;
using Android.Content;
using Android.Util;
using AndroidX.Core.App;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// Recordatorios semanales con <see cref="AlarmManager"/>: una alarma puntual (no repetitiva) por recordatorio y día.
/// Al sonar, <see cref="StudyReminderReceiver"/> programa la de la semana siguiente. Usa alarmas exactas si el sistema
/// lo permite (en Android 12+ hace falta el permiso de alarmas exactas); si no, inexactas, que el sistema puede retrasar.
/// </summary>
public sealed class StudyReminderPlatformService : IStudyReminderPlatformService
{
    // Códigos de PendingIntent: 5300–5341 para los avisos; 5101 era la alarma repetitiva del recordatorio diario
    // anterior (se cancela al programar); 5200–5215 son del Pomodoro.
    internal const int FirstRequestCode = 5300;
    internal const int Slots = 42;
    private const int LegacyRequestCode = 5101;

    public bool IsSupported => true;
    public int MaxOccurrences => Slots;

    public bool CanRemindOnTime => CanScheduleExact(global::Android.App.Application.Context);

    public Task RequestOnTimeRemindersAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || CanRemindOnTime) return Task.CompletedTask;
        var context = global::Android.App.Application.Context;
        var intent = new Intent(global::Android.Provider.Settings.ActionRequestScheduleExactAlarm,
            global::Android.Net.Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
        return Task.CompletedTask;
    }

    public async Task ScheduleAsync(IReadOnlyList<ReminderOccurrence> occurrences, bool requestPermission)
    {
        var context = global::Android.App.Application.Context;
        var alarmManager = GetAlarmManager(context)
            ?? throw new InvalidOperationException("No se pudo acceder al servicio de alarmas.");
        // Se cancela antes de comprobar el permiso: sin él no se mostrarían, y desactivar no debe dejar alarmas vivas.
        Cancel(context, alarmManager);

        var permission = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
        if (permission != PermissionStatus.Granted && requestPermission)
            permission = await Permissions.RequestAsync<Permissions.PostNotifications>();
        if (permission != PermissionStatus.Granted)
            throw new InvalidOperationException("No se concedió permiso para enviar notificaciones.");

        var exact = CanScheduleExact(context);
        var now = DateTime.Now;
        for (var i = 0; i < Math.Min(occurrences.Count, Slots); i++)
            ScheduleOccurrence(context, alarmManager, FirstRequestCode + i, occurrences[i], now, exact);
    }

    // En Android 13+ refleja también el permiso POST_NOTIFICATIONS; en versiones anteriores, si el usuario las apagó.
    public Task<bool> AreNotificationsAllowedAsync() =>
        Task.FromResult(NotificationManagerCompat.From(global::Android.App.Application.Context)?.AreNotificationsEnabled() == true);

    public Task CancelAllAsync()
    {
        var context = global::Android.App.Application.Context;
        if (GetAlarmManager(context) is { } alarmManager) Cancel(context, alarmManager);
        return Task.CompletedTask;
    }

    /// <summary>Programa la próxima vez (posterior a <paramref name="nowLocal"/>) que suena el aviso.</summary>
    internal static void ScheduleOccurrence(Context context, AlarmManager alarmManager, int requestCode,
        ReminderOccurrence occurrence, DateTime nowLocal, bool exact)
    {
        var intent = new Intent(context, typeof(StudyReminderReceiver))
            .PutExtra(StudyReminderReceiver.DayExtra, (int)occurrence.Day)
            .PutExtra(StudyReminderReceiver.MinuteExtra, (int)occurrence.Time.TotalMinutes)
            .PutExtra(StudyReminderReceiver.RequestCodeExtra, requestCode);
        var pendingIntent = PendingIntent.GetBroadcast(context, requestCode, intent, Flags(PendingIntentFlags.UpdateCurrent))
            ?? throw new InvalidOperationException("No se pudo crear la alarma del recordatorio.");
        // DateTime local → DateTimeOffset con el desfase de esa fecha (respeta el horario de verano).
        var at = new DateTimeOffset(DateTime.SpecifyKind(occurrence.NextAfter(nowLocal), DateTimeKind.Local));
        SetAlarm(alarmManager, at.ToUnixTimeMilliseconds(), pendingIntent, exact);
    }

    private static void SetAlarm(AlarmManager alarmManager, long atMillis, PendingIntent pendingIntent, bool exact)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(23))
            alarmManager.SetExact(AlarmType.RtcWakeup, atMillis, pendingIntent);
        else if (exact)
            alarmManager.SetExactAndAllowWhileIdle(AlarmType.RtcWakeup, atMillis, pendingIntent);
        else
            alarmManager.SetAndAllowWhileIdle(AlarmType.RtcWakeup, atMillis, pendingIntent);
    }

    private static void Cancel(Context context, AlarmManager alarmManager)
    {
        CancelCode(context, alarmManager, LegacyRequestCode);
        for (var i = 0; i < Slots; i++) CancelCode(context, alarmManager, FirstRequestCode + i);
    }

    // Los extras no cuentan al buscar un PendingIntent: basta con el mismo receptor y código.
    private static void CancelCode(Context context, AlarmManager alarmManager, int requestCode)
    {
        var intent = new Intent(context, typeof(StudyReminderReceiver));
        var pendingIntent = PendingIntent.GetBroadcast(context, requestCode, intent, Flags(PendingIntentFlags.NoCreate));
        if (pendingIntent is null) return;
        alarmManager.Cancel(pendingIntent);
        pendingIntent.Cancel();
    }

    internal static bool CanScheduleExact(Context context) =>
        !OperatingSystem.IsAndroidVersionAtLeast(31) || GetAlarmManager(context)?.CanScheduleExactAlarms() == true;

    internal static AlarmManager? GetAlarmManager(Context context) =>
        (AlarmManager?)context.GetSystemService(Context.AlarmService);

    internal static PendingIntentFlags Flags(PendingIntentFlags flags) =>
        OperatingSystem.IsAndroidVersionAtLeast(23) ? flags | PendingIntentFlags.Immutable : flags;
}

/// <summary>Muestra el recordatorio y programa el mismo aviso para la semana siguiente.</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class StudyReminderReceiver : BroadcastReceiver
{
    internal const string DayExtra = "studyflow.reminder.day";
    internal const string MinuteExtra = "studyflow.reminder.minute";
    internal const string RequestCodeExtra = "studyflow.reminder.code";
    private const string ChannelId = "studyflow_daily_reminder";
    private const string LogTag = "StudyFlow";
    // Un solo id: un recordatorio sustituye al anterior en la barra de notificaciones.
    private const int NotificationId = 5101;

    // Primero la semana siguiente y después la notificación: si mostrarla falla, la cadena de avisos sigue.
    // Ninguna excepción sale de OnReceive (cerraría el proceso).
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null) return;
        if (intent is not null) ScheduleNextWeek(context, intent);
        try
        {
            Notify(context);
        }
        catch (Exception ex)
        {
            Log.Warn(LogTag, $"No se pudo mostrar el recordatorio: {ex}");
        }
    }

    private static void Notify(Context context)
    {
        EnsureChannel(context);
        var builder = new NotificationCompat.Builder(context, ChannelId);
        builder.SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo);
        builder.SetContentTitle(AppResources.StudyReminderPlatform_NotificationTitle);
        builder.SetContentText(AppResources.StudyReminderPlatform_NotificationBody);
        builder.SetAutoCancel(true);
        if (context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty) is { } launch)
            builder.SetContentIntent(PendingIntent.GetActivity(context, NotificationId, launch,
                StudyReminderPlatformService.Flags(PendingIntentFlags.UpdateCurrent)));
        var notification = builder.Build();
        if (notification is not null) NotificationManagerCompat.From(context)?.Notify(NotificationId, notification);
    }

    /// <summary>
    /// Vuelve a programar este aviso a la misma hora local del mismo día de la semana siguiente. Se calcula desde la
    /// fecha local (no +7 × 24 h) por los cambios de hora, y desde un minuto después para que una alarma que se
    /// adelante unos instantes no vuelva a sonar hoy.
    /// </summary>
    private static void ScheduleNextWeek(Context context, Intent intent)
    {
        var requestCode = intent.GetIntExtra(RequestCodeExtra, -1);
        var day = intent.GetIntExtra(DayExtra, -1);
        var minute = intent.GetIntExtra(MinuteExtra, -1);
        if (requestCode < StudyReminderPlatformService.FirstRequestCode
            || requestCode >= StudyReminderPlatformService.FirstRequestCode + StudyReminderPlatformService.Slots
            || day is < 0 or > 6 || minute is < 0 or >= 1440)
            return;
        try
        {
            if (StudyReminderPlatformService.GetAlarmManager(context) is not { } alarmManager) return;
            // .NET guarda la zona horaria mientras vive el proceso; es barato y evita usar una zona antigua.
            TimeZoneInfo.ClearCachedData();
            var occurrence = new ReminderOccurrence((DayOfWeek)day, TimeSpan.FromMinutes(minute));
            StudyReminderPlatformService.ScheduleOccurrence(context, alarmManager, requestCode, occurrence,
                DateTime.Now.AddMinutes(1), StudyReminderPlatformService.CanScheduleExact(context));
        }
        catch (Exception ex)
        {
            // Sin ILogger aquí: el receptor lo crea el sistema. El aviso se recupera al reprogramar (reinicio o app).
            Log.Warn(LogTag, $"No se pudo programar el siguiente recordatorio: {ex}");
        }
    }

    private static void EnsureChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        EnsureChannelApi26(context);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android26.0")]
    private static void EnsureChannelApi26(Context context)
    {
        var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
        manager?.CreateNotificationChannel(new NotificationChannel(ChannelId,
            AppResources.StudyReminderPlatform_ChannelName, NotificationImportance.Default));
    }
}

/// <summary>
/// Reprograma los recordatorios al reiniciar el dispositivo (se pierden las alarmas), al cambiar la hora o la zona
/// horaria (las horas locales se recalculan) y al conceder las alarmas exactas.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = true, Permission = "android.permission.RECEIVE_BOOT_COMPLETED")]
[IntentFilter(new[]
{
    Intent.ActionBootCompleted,
    "android.intent.action.TIME_SET",
    "android.intent.action.TIMEZONE_CHANGED",
    "android.app.action.SCHEDULE_EXACT_ALARM_PERMISSION_STATE_CHANGED"
})]
public sealed class StudyReminderBootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        // Única excepción justificada al service locator: el sistema crea el BroadcastReceiver con su constructor sin
        // parámetros, así que no hay inyección por constructor. MauiApplication.OnCreate ya construyó el contenedor
        // aunque el proceso se haya abierto solo para este aviso.
        var service = IPlatformApplication.Current?.Services.GetService<StudyReminderService>();
        if (service is null) return;
        // Con el proceso vivo, .NET seguiría usando la zona horaria (y su desfase) que tenía en caché.
        if (intent?.Action is Intent.ActionTimezoneChanged or Intent.ActionTimeChanged)
            TimeZoneInfo.ClearCachedData();
        // GoAsync mantiene vivo el receptor mientras termina el trabajo async (lee SQLite y programa alarmas).
        var pending = GoAsync();
        _ = RescheduleAsync(service, pending);
    }

    // RescheduleAsync no lanza; Finish va en finally para liberar siempre el receptor.
    private static async Task RescheduleAsync(StudyReminderService service, PendingResult? pending)
    {
        try
        {
            await service.RescheduleAsync();
        }
        finally
        {
            pending?.Finish();
        }
    }
}
