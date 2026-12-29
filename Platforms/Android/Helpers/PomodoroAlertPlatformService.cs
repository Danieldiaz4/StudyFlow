using Android.App;
using Android.Content;
using AndroidX.Core.App;
using Microsoft.Maui.ApplicationModel;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// Avisos de fin de bloque con <see cref="AlarmManager"/>: una alarma por cambio de fase. Usa alarmas exactas si el
/// sistema lo permite (en Android 12+ hace falta el permiso de alarmas exactas); si no, inexactas, que el sistema
/// puede retrasar unos minutos en reposo.
/// </summary>
public sealed class PomodoroAlertPlatformService : IPomodoroAlertPlatformService
{
    // Códigos de PendingIntent reservados para los avisos (el recordatorio diario usa 5101).
    private const int FirstRequestCode = 5200;
    private const int AlertSlots = 16;

    public bool IsSupported => true;
    public int MaxAlerts => AlertSlots;

    public bool CanAlertOnTime => CanScheduleExact(global::Android.App.Application.Context);

    public Task RequestOnTimeAlertsAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31) || CanAlertOnTime) return Task.CompletedTask;
        var context = global::Android.App.Application.Context;
        var intent = new Intent(global::Android.Provider.Settings.ActionRequestScheduleExactAlarm,
            global::Android.Net.Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
        return Task.CompletedTask;
    }

    public async Task ScheduleAsync(IReadOnlyList<PomodoroAlert> alerts, bool requestPermission)
    {
        var permission = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
        if (permission != PermissionStatus.Granted && requestPermission)
            permission = await Permissions.RequestAsync<Permissions.PostNotifications>();
        if (permission != PermissionStatus.Granted)
            throw new InvalidOperationException("No se concedió permiso para enviar notificaciones.");

        var context = global::Android.App.Application.Context;
        var alarmManager = GetAlarmManager(context)
            ?? throw new InvalidOperationException("No se pudo acceder al servicio de alarmas.");
        Cancel(context, alarmManager);
        var exact = CanScheduleExact(context);
        for (var i = 0; i < Math.Min(alerts.Count, AlertSlots); i++)
        {
            var alert = alerts[i];
            var intent = new Intent(context, typeof(PomodoroAlertReceiver))
                .PutExtra(PomodoroAlertReceiver.TitleExtra, alert.Title)
                .PutExtra(PomodoroAlertReceiver.MessageExtra, alert.Message);
            var pendingIntent = PendingIntent.GetBroadcast(context, FirstRequestCode + i, intent, Flags(PendingIntentFlags.UpdateCurrent))
                ?? throw new InvalidOperationException("No se pudo crear el aviso del Pomodoro.");
            SetAlarm(alarmManager, alert.At.ToUnixTimeMilliseconds(), pendingIntent, exact);
        }
    }

    public Task CancelAsync()
    {
        var context = global::Android.App.Application.Context;
        if (GetAlarmManager(context) is { } alarmManager) Cancel(context, alarmManager);
        NotificationManagerCompat.From(context)?.Cancel(PomodoroAlertReceiver.NotificationId);
        return Task.CompletedTask;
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
        for (var i = 0; i < AlertSlots; i++)
        {
            var intent = new Intent(context, typeof(PomodoroAlertReceiver));
            var pendingIntent = PendingIntent.GetBroadcast(context, FirstRequestCode + i, intent, Flags(PendingIntentFlags.NoCreate));
            if (pendingIntent is null) continue;
            alarmManager.Cancel(pendingIntent);
            pendingIntent.Cancel();
        }
    }

    private static bool CanScheduleExact(Context context) =>
        !OperatingSystem.IsAndroidVersionAtLeast(31) || GetAlarmManager(context)?.CanScheduleExactAlarms() == true;

    private static AlarmManager? GetAlarmManager(Context context) =>
        (AlarmManager?)context.GetSystemService(Context.AlarmService);

    private static PendingIntentFlags Flags(PendingIntentFlags flags) =>
        OperatingSystem.IsAndroidVersionAtLeast(23) ? flags | PendingIntentFlags.Immutable : flags;
}

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class PomodoroAlertReceiver : BroadcastReceiver
{
    internal const string TitleExtra = "studyflow.pomodoro.title";
    internal const string MessageExtra = "studyflow.pomodoro.message";
    private const string ChannelId = "studyflow_pomodoro";
    // Un solo id: cada aviso sustituye al anterior en la barra de notificaciones.
    internal const int NotificationId = 5200;

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null) return;
        EnsureChannel(context);
        var builder = new NotificationCompat.Builder(context, ChannelId);
        builder.SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo);
        builder.SetContentTitle(intent?.GetStringExtra(TitleExtra) ?? AppResources.Session_Pomodoro);
        builder.SetContentText(intent?.GetStringExtra(MessageExtra) ?? AppResources.PomodoroAlert_DefaultMessage);
        builder.SetPriority(NotificationCompat.PriorityHigh);
        builder.SetCategory(NotificationCompat.CategoryAlarm);
        builder.SetAutoCancel(true);
        // En primer plano suena el tono de la app (SessionSoundService): la notificación sale en silencio.
        if (IPlatformApplication.Current?.Services.GetService<AppForeground>() is { IsForeground: true }) builder.SetSilent(true);
        if (context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty) is { } launch)
        {
            var flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(23)) flags |= PendingIntentFlags.Immutable;
            builder.SetContentIntent(PendingIntent.GetActivity(context, NotificationId, launch, flags));
        }
        var notification = builder.Build();
        if (notification is not null) NotificationManagerCompat.From(context)?.Notify(NotificationId, notification);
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
            AppResources.PomodoroAlert_ChannelName, NotificationImportance.High));
    }
}
