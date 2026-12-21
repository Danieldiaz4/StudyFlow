using System.Globalization;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Textos comunes de compartir logros, actividad y perfiles de amistades (etapa 3): mensajes por
/// <see cref="SharingResultStatus"/>, aviso de datos antiguos y presentación de los estados de compartir.
/// </summary>
public static class SharingMessages
{
    public static string NotSignedInMessage => AppResources.SharingMessages_NotSignedIn;
    public static string SessionExpiredMessage => AppResources.SharingMessages_SessionExpired;
    public static string SignedOutMessage => AppResources.SharingMessages_SignedOut;
    public static string AccountChangedMessage => AppResources.SharingMessages_AccountChanged;
    public static string NoNetworkMessage => AppResources.SharingMessages_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.SharingMessages_ServerNotConfigured;
    public static string PostNotFoundMessage => AppResources.SharingMessages_PostNotFound;
    public static string ProfileNotFoundMessage => AppResources.SharingMessages_ProfileNotFound;
    public static string OwnPostMessage => AppResources.SharingMessages_OwnPost;
    public static string InvalidCursorMessage => AppResources.SharingMessages_InvalidCursor;
    public static string NotUnlockedMessage => AppResources.SharingMessages_NotUnlocked;
    public static string NotSharedMessage => AppResources.SharingMessages_NotShared;

    // Estado de compartir de un logro propio (texto e icono distintos: no solo color).
    public static string NotSharedText => AppResources.SharingMessages_NotSharedText;
    public static string PendingText => AppResources.SharingMessages_PendingText;
    public static string SharedText => AppResources.SharingMessages_SharedText;

    /// <summary>Mensaje en español, sin detalles técnicos, para cada resultado fallido.</summary>
    public static string DescribeFailure(SharingResult result) => result.Status switch
    {
        SharingResultStatus.ValidationFailed => FriendsViewModel.CheckDataMessage,
        SharingResultStatus.NotSignedIn => NotSignedInMessage,
        SharingResultStatus.SessionExpired => SessionExpiredMessage,
        SharingResultStatus.StorageFailed => FriendsViewModel.StorageFailedMessage,
        SharingResultStatus.AccountChanged => AccountChangedMessage,
        SharingResultStatus.NoNetwork => NoNetworkMessage,
        SharingResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        SharingResultStatus.ServerUnavailable => FriendsViewModel.ServerUnavailableMessage,
        SharingResultStatus.TooManyRequests => AccountViewModel.DescribeTooManyRequests(result.RetryAfter),
        SharingResultStatus.NotFound => PostNotFoundMessage,
        SharingResultStatus.OwnPost => OwnPostMessage,
        SharingResultStatus.InvalidCursor => InvalidCursorMessage,
        SharingResultStatus.NotUnlocked => NotUnlockedMessage,
        SharingResultStatus.NotShared => NotSharedMessage,
        _ => FriendsViewModel.UnexpectedErrorMessage
    };

    /// <summary>«Mostrando los datos de las 18:30; pueden no estar actualizados.» (con la fecha si no es de hoy).</summary>
    public static string BuildStaleNotice(DateTimeOffset retrievedAtUtc, TimeProvider time)
    {
        var zone = time.LocalTimeZone;
        var retrieved = TimeZoneInfo.ConvertTime(retrievedAtUtc, zone);
        var today = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).Date;
        var culture = CultureInfo.CurrentCulture;
        return retrieved.Date == today
            ? string.Format(culture, AppResources.SharingMessages_StaleNoticeToday,
                retrieved.ToString(AppResources.SharingMessages_TimeFormat, culture))
            : string.Format(culture, AppResources.SharingMessages_StaleNoticeOtherDay,
                retrieved.ToString(AppResources.SharingMessages_DateTimeFormat, culture));
    }

    /// <summary>
    /// Fecha relativa de una publicación: «Ahora mismo», «Hace 5 min», «Hace 3 h», «Ayer», «Hace 4 días» o
    /// «3 de noviembre» («3 de noviembre de 2025» si no es de este año). Se calcula con la fecha local.
    /// </summary>
    public static string FormatRelative(DateTime utc, TimeProvider time)
    {
        var zone = time.LocalTimeZone;
        var nowUtc = time.GetUtcNow();
        var whenUtc = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        var elapsed = nowUtc - whenUtc;
        var culture = CultureInfo.CurrentCulture;
        if (elapsed < TimeSpan.FromMinutes(1)) return AppResources.SharingMessages_JustNow;
        if (elapsed < TimeSpan.FromHours(1))
            return string.Format(culture, AppResources.SharingMessages_MinutesAgo, (int)elapsed.TotalMinutes);
        var local = TimeZoneInfo.ConvertTime(whenUtc, zone);
        var today = TimeZoneInfo.ConvertTime(nowUtc, zone).Date;
        var days = (today - local.Date).Days;
        if (days == 0) return string.Format(culture, AppResources.SharingMessages_HoursAgo, (int)elapsed.TotalHours);
        if (days == 1) return AppResources.SharingMessages_Yesterday;
        if (days < 7) return string.Format(culture, AppResources.SharingMessages_DaysAgo, days);
        return local.Year == today.Year
            ? local.ToString(AppResources.Common_DateDayMonthFormat, culture)
            : local.ToString(AppResources.Common_DateLongFormat, culture);
    }

    /// <summary>«3 de noviembre de 2026» en la zona local.</summary>
    public static string FormatDate(DateTime utc, TimeProvider time) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), time.LocalTimeZone)
            .ToString(AppResources.Common_DateLongFormat, CultureInfo.CurrentCulture);

    public static string StateText(AchievementShareState state) => state switch
    {
        AchievementShareState.Pending => PendingText,
        AchievementShareState.Shared => SharedText,
        _ => NotSharedText
    };

    public static string StateIcon(AchievementShareState state) => state switch
    {
        AchievementShareState.Pending => Helpers.Icons.Schedule,
        AchievementShareState.Shared => Helpers.Icons.StatusDone,
        _ => Helpers.Icons.StatusTodo
    };

    /// <summary>«1 reacción» / «3 reacciones» / «Sin reacciones».</summary>
    public static string ReactionCount(int count) => count switch
    {
        0 => AppResources.SharingMessages_NoReactions,
        1 => AppResources.SharingMessages_ReactionCount_One,
        _ => string.Format(CultureInfo.CurrentCulture, AppResources.SharingMessages_ReactionCount_Other, count)
    };
}
