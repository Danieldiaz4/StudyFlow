using System.Globalization;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Textos comunes de los retos cooperativos (etapa 4): mensajes por <see cref="ChallengesResultStatus"/>, estados
/// legibles, periodos, tiempo restante y progreso. Sin dependencias de MAUI para poder probarlos.
/// </summary>
public static class ChallengeMessages
{
    public static string NotSignedInMessage => AppResources.ChallengeMessages_NotSignedIn;
    public static string SessionExpiredMessage => AppResources.ChallengeMessages_SessionExpired;
    public static string SignedOutMessage => AppResources.ChallengeMessages_SignedOut;
    public static string AccountChangedMessage => AppResources.ChallengeMessages_AccountChanged;
    public static string NoNetworkMessage => AppResources.ChallengeMessages_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.ChallengeMessages_ServerNotConfigured;
    public static string NotFoundTitle => AppResources.ChallengeMessages_NotFoundTitle;
    public static string NotFoundMessage => AppResources.ChallengeMessages_NotFound;
    public static string InvalidTimeZoneMessage => AppResources.ChallengeMessages_InvalidTimeZone;
    public static string NotFriendsMessage => AppResources.ChallengeMessages_NotFriends;
    public static string ForbiddenMessage => AppResources.ChallengeMessages_Forbidden;
    public static string ChallengeStartedMessage => AppResources.ChallengeMessages_ChallengeStarted;
    public static string ChallengeEndedMessage => AppResources.ChallengeMessages_ChallengeEnded;
    public static string AccountBlockedMessage => AppResources.ChallengeMessages_AccountBlocked;
    public static string BlockedByAccountMessage => AppResources.ChallengeMessages_BlockedByAccount;
    public static string SubmissionClosedMessage => AppResources.ChallengeMessages_SubmissionClosed;
    public static string ChallengeNotStartedMessage => AppResources.ChallengeMessages_ChallengeNotStarted;

    /// <summary>Lo que ve el grupo (decisión de producto 6). Se muestra al crear y al aceptar.</summary>
    public static string SharedWithGroupText => AppResources.ChallengeMessages_SharedWithGroup;

    public static string ProvisionalText => AppResources.ChallengeMessages_Provisional;

    public static string BadgeText => AppResources.ChallengeMessages_Badge;

    // Estados legibles (siempre con icono y texto, nunca solo color).
    public static string InvitationStatusText => AppResources.ChallengeMessages_InvitationStatus;
    public static string PendingStatusText => AppResources.ChallengeMessages_PendingStatus;
    public static string ActiveStatusText => AppResources.ChallengeMessages_ActiveStatus;
    public static string GradingStatusText => AppResources.ChallengeMessages_GradingStatus;
    public static string SucceededStatusText => AppResources.ChallengeMessages_SucceededStatus;
    public static string FailedStatusText => AppResources.ChallengeMessages_FailedStatus;
    public static string CancelledStatusText => AppResources.ChallengeMessages_CancelledStatus;
    public static string LeftStatusText => AppResources.ChallengeMessages_LeftStatus;

    public static string ChallengeLimitMessage =>
        string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_ChallengeLimit, ChallengeRules.MaxUnfinishedChallenges);

    public static string ParticipantLimitMessage =>
        string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_ParticipantLimit, ChallengeRules.MaxParticipants);

    /// <summary>
    /// Orden de las caras de un reto (§11): la propia persona primero y el resto por nombre en orden alfabético. Nunca por
    /// minutos ni por progreso: no hay clasificación.
    /// </summary>
    public static IReadOnlyList<ChallengeParticipant> OrderParticipants(IEnumerable<ChallengeParticipant> participants)
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        return participants
            .OrderBy(p => p.IsMe ? 0 : 1)
            .ThenBy(p => p.DisplayName?.Trim() ?? string.Empty, comparer)
            .ThenBy(p => p.AccountId)
            .ToArray();
    }

    /// <summary>«71 %» (porcentaje de la meta, sin decimales, con el formato del idioma).</summary>
    public static string PercentText(double fraction) =>
        Math.Clamp(fraction, 0d, 1d).ToString("P0", CultureInfo.CurrentCulture);

    /// <summary>«Escribe la meta en minutos, de 15 a 3000.».</summary>
    public static string GoalHelp =>
        string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_GoalHelp,
            ChallengeRules.GoalMinutesMin, ChallengeRules.GoalMinutesMax);

    /// <summary>Mensaje en español, sin detalles técnicos, para cada resultado fallido.</summary>
    public static string DescribeFailure(ChallengesResult result) => result.Status switch
    {
        ChallengesResultStatus.ValidationFailed => CommonMessages.CheckDataMessage,
        ChallengesResultStatus.NotSignedIn => NotSignedInMessage,
        ChallengesResultStatus.SessionExpired => SessionExpiredMessage,
        ChallengesResultStatus.StorageFailed => CommonMessages.StorageFailedMessage,
        ChallengesResultStatus.AccountChanged => AccountChangedMessage,
        ChallengesResultStatus.NoNetwork => NoNetworkMessage,
        ChallengesResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        ChallengesResultStatus.ServerUnavailable => CommonMessages.ServerUnavailableMessage,
        ChallengesResultStatus.TooManyRequests => AccountViewModel.DescribeTooManyRequests(result.RetryAfter),
        ChallengesResultStatus.NotFound => NotFoundMessage,
        ChallengesResultStatus.InvalidTimeZone => InvalidTimeZoneMessage,
        ChallengesResultStatus.NotFriends => NotFriendsMessage,
        ChallengesResultStatus.ChallengeLimit => ChallengeLimitMessage,
        ChallengesResultStatus.ParticipantLimit => ParticipantLimitMessage,
        ChallengesResultStatus.Forbidden => ForbiddenMessage,
        ChallengesResultStatus.ChallengeStarted => ChallengeStartedMessage,
        ChallengesResultStatus.ChallengeEnded => ChallengeEndedMessage,
        ChallengesResultStatus.AccountBlocked => AccountBlockedMessage,
        ChallengesResultStatus.BlockedByAccount => BlockedByAccountMessage,
        ChallengesResultStatus.SubmissionClosed => SubmissionClosedMessage,
        ChallengesResultStatus.ChallengeNotStarted => ChallengeNotStartedMessage,
        _ => CommonMessages.UnexpectedErrorMessage
    };

    /// <summary>
    /// Por qué no se ha podido cargar la lista de amistades al invitar a un reto (los estados que devuelve la consulta
    /// de amigos), con los textos de los retos.
    /// </summary>
    public static string DescribeFriendsFailure(FriendsResult result) => result.Status switch
    {
        FriendsResultStatus.ValidationFailed => CommonMessages.CheckDataMessage,
        FriendsResultStatus.NotSignedIn => NotSignedInMessage,
        FriendsResultStatus.SessionExpired => SessionExpiredMessage,
        FriendsResultStatus.StorageFailed => CommonMessages.StorageFailedMessage,
        FriendsResultStatus.AccountChanged => AccountChangedMessage,
        FriendsResultStatus.NoNetwork => NoNetworkMessage,
        FriendsResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        FriendsResultStatus.ServerUnavailable => CommonMessages.ServerUnavailableMessage,
        FriendsResultStatus.TooManyRequests => AccountViewModel.DescribeTooManyRequests(result.RetryAfter),
        _ => CommonMessages.UnexpectedErrorMessage
    };

    /// <summary>Primer mensaje de un campo de <see cref="ChallengesResult.FieldErrors"/>, o null.</summary>
    public static string? FieldError(ChallengesResult result, string field) =>
        result.FieldErrors.FirstOrDefault(e => string.Equals(e.Key, field, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));

    /// <summary>Fallos de conexión con el servidor: si hay caché, se muestra con el aviso de datos antiguos.</summary>
    public static bool IsConnectivityFailure(ChallengesResultStatus status) => status is
        ChallengesResultStatus.NoNetwork or ChallengesResultStatus.ServerUnavailable or
        ChallengesResultStatus.ServerNotConfigured or ChallengesResultStatus.TooManyRequests;

    /// <summary>Estado legible del reto desde el punto de vista de esta cuenta.</summary>
    public static string StatusText(ChallengeSummary summary)
    {
        if (summary.IsInvitation) return InvitationStatusText;
        if (summary.MyState == ChallengeParticipantState.Left && !summary.IsFinished) return LeftStatusText;
        return summary.Status switch
        {
            ChallengeStatus.Pending => PendingStatusText,
            ChallengeStatus.Active => ActiveStatusText,
            ChallengeStatus.Grading => GradingStatusText,
            ChallengeStatus.Succeeded => SucceededStatusText,
            ChallengeStatus.Failed => FailedStatusText,
            _ => CancelledStatusText
        };
    }

    /// <summary>Icono del estado (distinto en cada uno: no se distingue solo por color).</summary>
    public static string StatusIcon(ChallengeSummary summary)
    {
        if (summary.IsInvitation) return Icons.Notifications;
        return summary.Status switch
        {
            ChallengeStatus.Pending => Icons.Schedule,
            ChallengeStatus.Active => Icons.Timer,
            ChallengeStatus.Grading => Icons.StatusInProgress,
            ChallengeStatus.Succeeded => Icons.StatusDone,
            ChallengeStatus.Failed => Icons.Flag,
            _ => Icons.Archive
        };
    }

    /// <summary>«Cancelado: quien lo organizaba salió antes del inicio.»…</summary>
    public static string CancelReasonText(ChallengeCancelReason? reason) => reason switch
    {
        ChallengeCancelReason.OrganizerLeft => AppResources.ChallengeMessages_CancelOrganizerLeft,
        ChallengeCancelReason.NotEnoughParticipants => AppResources.ChallengeMessages_CancelNotEnoughParticipants,
        ChallengeCancelReason.NoActiveParticipants => AppResources.ChallengeMessages_CancelNoActiveParticipants,
        _ => AppResources.ChallengeMessages_CancelGeneric
    };

    /// <summary>«45 de 90 min»; sin meta, «Sin meta todavía».</summary>
    public static string ProgressText(int seconds, int? goalMinutes) =>
        goalMinutes is { } goal
            ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_Progress, seconds / 60, goal)
            : AppResources.ChallengeMessages_NoGoalYet;

    /// <summary>«45 de 90 minutos» para lectores de pantalla.</summary>
    public static string SpokenProgress(int seconds, int? goalMinutes) =>
        goalMinutes is { } goal
            ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_SpokenProgress, seconds / 60, goal)
            : AppResources.ChallengeMessages_SpokenNoGoalYet;

    /// <summary>«3 de 4 han cumplido» / «1 de 1 ha cumplido» / «Sin participantes activos».</summary>
    public static string MetText(int metCount, int activeCount) => activeCount switch
    {
        0 => AppResources.ChallengeMessages_NoActiveParticipants,
        1 => string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_Met_One, metCount),
        _ => string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_Met_Other, metCount, activeCount)
    };

    /// <summary>Zona del reto por su id IANA; si el sistema no la conoce, <paramref name="fallback"/>.</summary>
    public static TimeZoneInfo ResolveZone(string? timeZoneId, TimeZoneInfo fallback) =>
        !string.IsNullOrWhiteSpace(timeZoneId) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone) ? zone : fallback;

    /// <summary>true si la zona del reto y la local tienen la misma hora en todo el periodo.</summary>
    public static bool SameClock(TimeZoneInfo a, TimeZoneInfo b, DateTimeOffset startUtc, DateTimeOffset endUtc) =>
        a.GetUtcOffset(startUtc) == b.GetUtcOffset(startUtc) && a.GetUtcOffset(endUtc) == b.GetUtcOffset(endUtc);

    /// <summary>
    /// «Del 24 al 30 de noviembre», «Del 28 de noviembre al 4 de diciembre» o con años si cambian. Días del reto en
    /// <paramref name="zone"/>; el fin es exclusivo (00:00 del octavo día).
    /// </summary>
    public static string FormatPeriod(DateTimeOffset startUtc, DateTimeOffset endUtc, TimeZoneInfo zone)
    {
        var first = TimeZoneInfo.ConvertTime(startUtc, zone).Date;
        var last = TimeZoneInfo.ConvertTime(endUtc, zone).AddTicks(-1).Date;
        if (last < first) last = first;
        var culture = CultureInfo.CurrentCulture;
        var (startFormat, endFormat) = first.Year != last.Year
            ? (AppResources.Common_DateLongFormat, AppResources.Common_DateLongFormat)
            : first.Month != last.Month
                ? (AppResources.Common_DateDayMonthFormat, AppResources.Common_DateDayMonthFormat)
                : (AppResources.ChallengeMessages_PeriodSameMonthStartFormat, AppResources.ChallengeMessages_PeriodSameMonthEndFormat);
        return string.Format(culture, AppResources.ChallengeMessages_PeriodRange,
            first.ToString(startFormat, culture), last.ToString(endFormat, culture));
    }

    /// <summary>«Del lunes 24 de noviembre a las 06:00 al lunes 1 de diciembre a las 06:00» en <paramref name="zone"/>.</summary>
    public static string FormatPeriodWithTime(DateTimeOffset startUtc, DateTimeOffset endUtc, TimeZoneInfo zone)
    {
        var culture = CultureInfo.CurrentCulture;
        var format = AppResources.ChallengeMessages_PeriodWithTimeFormat;
        return string.Format(culture, AppResources.ChallengeMessages_PeriodRange,
            TimeZoneInfo.ConvertTime(startUtc, zone).ToString(format, culture),
            TimeZoneInfo.ConvertTime(endUtc, zone).ToString(format, culture));
    }

    /// <summary>
    /// «Empieza en 2 días y 3 h», «Quedan 5 h», «El resultado se cierra en 30 h» o vacío si ya está terminado.
    /// </summary>
    public static string TimeRemainingText(ChallengeSummary summary, DateTimeOffset now) => summary.Status switch
    {
        ChallengeStatus.Pending when summary.StartUtc > now =>
            string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_StartsIn, FormatSpan(summary.StartUtc - now)),
        ChallengeStatus.Active when summary.EndUtc > now =>
            string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_TimeLeft, FormatSpan(summary.EndUtc - now)),
        ChallengeStatus.Grading when summary.SubmissionClosesUtc > now =>
            string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeMessages_ResultClosesIn, FormatSpan(summary.SubmissionClosesUtc - now)),
        _ => string.Empty
    };

    /// <summary>«3 días y 4 h», «1 día», «5 h», «20 min» (como mínimo «1 min»).</summary>
    public static string FormatSpan(TimeSpan span)
    {
        var culture = CultureInfo.CurrentCulture;
        if (span.TotalDays >= 1)
        {
            var days = (int)span.TotalDays;
            var dayText = days == 1
                ? AppResources.ChallengeMessages_Days_One
                : string.Format(culture, AppResources.ChallengeMessages_Days_Other, days);
            return span.Hours > 0 ? string.Format(culture, AppResources.ChallengeMessages_DaysAndHours, dayText, span.Hours) : dayText;
        }
        if (span.TotalHours >= 1) return string.Format(culture, AppResources.ChallengeMessages_Hours, (int)span.TotalHours);
        return string.Format(culture, AppResources.ChallengeMessages_Minutes, Math.Max(1, (int)Math.Ceiling(span.TotalMinutes)));
    }
}
