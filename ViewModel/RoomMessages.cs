using System.Globalization;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Textos comunes de las salas de estudio (etapa 5): mensajes por <see cref="RoomsResultStatus"/>, fases, presencia,
/// duraciones y el resumen final. Sin dependencias de MAUI para poder probarlos.
/// </summary>
public static class RoomMessages
{
    public static string NotSignedInMessage => AppResources.RoomMessages_NotSignedIn;
    public static string SessionExpiredMessage => AppResources.RoomMessages_SessionExpired;
    public static string AccountChangedMessage => AppResources.RoomMessages_AccountChanged;
    public static string NoNetworkMessage => AppResources.RoomMessages_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.RoomMessages_ServerNotConfigured;
    public static string NotFoundTitle => AppResources.RoomMessages_NotFoundTitle;
    public static string NotFoundMessage => AppResources.RoomMessages_NotFound;
    public static string InvalidCodeMessage => AppResources.RoomMessages_InvalidCode;
    public static string NotFriendsMessage => AppResources.RoomMessages_NotFriends;
    public static string ForbiddenMessage => AppResources.RoomMessages_Forbidden;
    public static string RoomFullMessage => AppResources.RoomMessages_RoomFull;
    public static string RoomLimitMessage => AppResources.RoomMessages_RoomLimit;
    public static string RemovedMessage => AppResources.RoomMessages_Removed;
    public static string AccountBlockedMessage => AppResources.RoomMessages_AccountBlocked;
    public static string BlockedByAccountMessage => AppResources.RoomMessages_BlockedByAccount;
    public static string InvalidStateMessage => AppResources.RoomMessages_InvalidState;
    public static string NotEnoughParticipantsMessage => AppResources.RoomMessages_NotEnoughParticipants;
    public static string LocalSessionActiveMessage => AppResources.RoomMessages_LocalSessionActive;
    public static string AlreadyInRoomMessage => AppResources.RoomMessages_AlreadyInRoom;
    public static string GoalNotAvailableMessage => AppResources.RoomMessages_GoalNotAvailable;
    public static string LocalStorageFailedMessage => AppResources.RoomMessages_LocalStorageFailed;
    public static string ConnectionLostText => AppResources.RoomMessages_ConnectionLost;

    // Salir sin conexión.
    public static string LeaveOfflineTitle => AppResources.RoomMessages_LeaveOfflineTitle;
    public static string LeaveOfflineMessage => AppResources.RoomMessages_LeaveOfflineMessage;
    public static string LeaveAnywayAction => AppResources.RoomMessages_LeaveAnyway;
    public static string GoalDeletedSavedText => AppResources.RoomMessages_GoalDeletedSaved;

    /// <summary>Lo que ve la sala (decisión de producto 5) y dónde se guarda el estudio (decisión 6).</summary>
    public static string SharedWithRoomText => AppResources.RoomMessages_SharedWithRoom;

    // Fases y estados (siempre con icono y texto, nunca solo color).
    public static string LobbyPhaseText => AppResources.RoomMessages_LobbyPhase;
    public static string PausedPhaseText => AppResources.RoomMessages_PausedPhase;
    public static string BreakPhaseText => AppResources.RoomMessages_BreakPhase;
    public static string CompletedPhaseText => AppResources.RoomMessages_CompletedPhase;
    public static string EndedPhaseText => AppResources.RoomMessages_EndedPhase;

    // Presencia.
    public static string StudyingText => AppResources.RoomMessages_Studying;
    public static string RestingText => AppResources.RoomMessages_Resting;
    public static string WaitingText => AppResources.RoomMessages_Waiting;
    public static string DisconnectedText => AppResources.RoomMessages_Disconnected;

    /// <summary>Mensaje en el idioma de la app, sin detalles técnicos, para cada resultado fallido.</summary>
    public static string DescribeFailure(RoomsResult result) => result.Status switch
    {
        RoomsResultStatus.ValidationFailed => FriendsViewModel.CheckDataMessage,
        RoomsResultStatus.NotSignedIn => NotSignedInMessage,
        RoomsResultStatus.SessionExpired => SessionExpiredMessage,
        RoomsResultStatus.StorageFailed => FriendsViewModel.StorageFailedMessage,
        RoomsResultStatus.AccountChanged => AccountChangedMessage,
        RoomsResultStatus.NoNetwork => NoNetworkMessage,
        RoomsResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        RoomsResultStatus.ServerUnavailable => FriendsViewModel.ServerUnavailableMessage,
        RoomsResultStatus.TooManyRequests => AccountViewModel.DescribeTooManyRequests(result.RetryAfter),
        RoomsResultStatus.NotFound => NotFoundMessage,
        RoomsResultStatus.InvalidCode => InvalidCodeMessage,
        RoomsResultStatus.NotFriends => NotFriendsMessage,
        RoomsResultStatus.Forbidden => ForbiddenMessage,
        RoomsResultStatus.RoomFull => RoomFullMessage,
        RoomsResultStatus.RoomLimit => RoomLimitMessage,
        RoomsResultStatus.Removed => RemovedMessage,
        RoomsResultStatus.AccountBlocked => AccountBlockedMessage,
        RoomsResultStatus.BlockedByAccount => BlockedByAccountMessage,
        RoomsResultStatus.InvalidState => InvalidStateMessage,
        RoomsResultStatus.NotEnoughParticipants => NotEnoughParticipantsMessage,
        RoomsResultStatus.LocalSessionActive => LocalSessionActiveMessage,
        RoomsResultStatus.AlreadyInRoom => AlreadyInRoomMessage,
        RoomsResultStatus.GoalNotAvailable => GoalNotAvailableMessage,
        RoomsResultStatus.LocalStorageFailed => LocalStorageFailedMessage,
        _ => FriendsViewModel.UnexpectedErrorMessage
    };

    /// <summary>Primer mensaje de un campo de <see cref="RoomsResult.FieldErrors"/>, o null.</summary>
    public static string? FieldError(RoomsResult result, string field) =>
        result.FieldErrors.FirstOrDefault(e => string.Equals(e.Key, field, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));

    /// <summary>Fallos de red o de servidor: la sala se proyecta con lo último conocido y se espera más entre consultas.</summary>
    public static bool IsConnectivityFailure(RoomsResultStatus status) => status is
        RoomsResultStatus.NoNetwork or RoomsResultStatus.ServerUnavailable or
        RoomsResultStatus.ServerNotConfigured or RoomsResultStatus.TooManyRequests;

    /// <summary>«Estudio · bloque 2 de 4», «Descanso», «En espera», «En pausa», «Sala terminada».</summary>
    public static string PhaseText(RoomStatus status, RoomPhase phase, int blocks) => status switch
    {
        RoomStatus.Lobby => LobbyPhaseText,
        RoomStatus.Ended => EndedPhaseText,
        RoomStatus.Paused => phase.Kind == RoomPhaseKind.Study
            ? string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_PausedBlockFormat, phase.Block, blocks)
            : PausedPhaseText,
        _ => phase.Kind switch
        {
            RoomPhaseKind.Study =>
                string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_StudyBlockFormat, phase.Block, blocks),
            RoomPhaseKind.Break => BreakPhaseText,
            _ => CompletedPhaseText
        }
    };

    /// <summary>Icono distinto para cada fase (no se distingue solo por color).</summary>
    public static string PhaseIcon(RoomStatus status, RoomPhase phase) => status switch
    {
        RoomStatus.Lobby => Icons.Schedule,
        RoomStatus.Paused => Icons.Pause,
        RoomStatus.Ended => Icons.StatusDone,
        _ => phase.Kind switch
        {
            RoomPhaseKind.Study => Icons.Timer,
            RoomPhaseKind.Break => Icons.StatusInProgress,
            _ => Icons.StatusDone
        }
    };

    /// <summary>Nombre hablado de la fase para la cuenta atrás: «Estudio», «Descanso», «En pausa»…</summary>
    public static string SpokenPhase(RoomStatus status, RoomPhase phase) => status switch
    {
        RoomStatus.Lobby => LobbyPhaseText,
        RoomStatus.Paused => PausedPhaseText,
        RoomStatus.Ended => EndedPhaseText,
        _ => phase.Kind switch
        {
            RoomPhaseKind.Study => AppResources.RoomMessages_StudyPhase,
            RoomPhaseKind.Break => BreakPhaseText,
            _ => CompletedPhaseText
        }
    };

    /// <summary>«12:05» o «1:02:05» (redondeando hacia arriba al segundo, como un temporizador).</summary>
    public static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
        var seconds = (long)Math.Ceiling(remaining.TotalSeconds);
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        var secs = seconds % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{secs:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{secs:00}");
    }

    /// <summary>Minutos que se anuncian: redondeo hacia arriba (con 11 min 10 s quedan «12 minutos»).</summary>
    public static int SpokenMinutes(TimeSpan remaining) =>
        remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalMinutes);

    /// <summary>«quedan 12 minutos», «queda 1 minuto», «menos de un minuto».</summary>
    public static string SpokenRemaining(TimeSpan remaining)
    {
        var minutes = SpokenMinutes(remaining);
        return minutes switch
        {
            0 => AppResources.RoomMessages_SpokenNoTimeLeft,
            1 => remaining < TimeSpan.FromMinutes(1)
                ? AppResources.RoomMessages_SpokenLessThanMinute
                : AppResources.RoomMessages_SpokenMinutesLeft_One,
            _ => string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_SpokenMinutesLeft_Other, minutes)
        };
    }

    /// <summary>«1 h 55 min», «45 min», «2 h».</summary>
    public static string FormatMinutes(int totalMinutes)
    {
        if (totalMinutes < 0) totalMinutes = 0;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        return hours switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_MinutesFormat, minutes),
            _ when minutes == 0 => string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_HoursFormat, hours),
            _ => string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_HoursMinutesFormat, hours, minutes)
        };
    }

    /// <summary>«4 bloques de 25 min con descansos de 5 min» / «1 bloque de 50 min».</summary>
    public static string PlanText(RoomPlan plan) => plan.Blocks == 1
        ? string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_PlanText_One, plan.StudyMinutes)
        : string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_PlanText_Other,
            plan.Blocks, plan.StudyMinutes, plan.BreakMinutes);

    public static string PresenceText(RoomPresence presence) => presence switch
    {
        RoomPresence.Studying => StudyingText,
        RoomPresence.Resting => RestingText,
        RoomPresence.Waiting => WaitingText,
        _ => DisconnectedText
    };

    public static string PresenceIcon(RoomPresence presence) => presence switch
    {
        RoomPresence.Studying => Icons.Timer,
        RoomPresence.Resting => Icons.StatusInProgress,
        RoomPresence.Waiting => Icons.Schedule,
        _ => Icons.StatusTodo
    };

    /// <summary>«Sala terminada · has estudiado 45 min en “Repasar async”».</summary>
    public static string SummaryText(int studiedMinutes, string? goalTitle) =>
        string.IsNullOrWhiteSpace(goalTitle)
            ? string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_Summary, studiedMinutes)
            : string.Format(CultureInfo.CurrentCulture, AppResources.RoomMessages_SummaryWithGoal, studiedMinutes, goalTitle.Trim());

    /// <summary>Por qué terminó la participación (texto bajo el resumen).</summary>
    public static string FinishReasonText(RoomFinishReason reason, RoomEndReason? endReason) => reason switch
    {
        RoomFinishReason.Left => AppResources.RoomMessages_FinishLeft,
        RoomFinishReason.NotAvailable => NotFoundMessage,
        RoomFinishReason.AccountChanged => AppResources.RoomMessages_FinishAccountChanged,
        RoomFinishReason.Stale => AppResources.RoomMessages_FinishStale,
        _ => EndReasonText(endReason)
    };

    public static string EndReasonText(RoomEndReason? endReason) => endReason switch
    {
        RoomEndReason.Completed => AppResources.RoomMessages_EndCompleted,
        RoomEndReason.OrganizerEnded => AppResources.RoomMessages_EndOrganizerEnded,
        RoomEndReason.OrganizerLeft => AppResources.RoomMessages_EndOrganizerLeft,
        RoomEndReason.Expired => AppResources.RoomMessages_EndExpired,
        _ => AppResources.RoomMessages_EndOther
    };

    /// <summary>«Guardado en tu historial.» o por qué no se guardó nada.</summary>
    /// <remarks>Si hubo estudio y aun así no hay sesión, es que el objetivo se borró durante la sala.</remarks>
    public static string SavedText(RoomFinishSummary summary) =>
        summary.Session is not null ? AppResources.RoomMessages_SavedSession
        : summary.Studied >= TimeSpan.FromSeconds(1) ? GoalDeletedSavedText
        : AppResources.RoomMessages_NothingSaved;

    /// <summary>«viernes 28 de noviembre a las 18:30» en la zona indicada.</summary>
    /// <param name="format">Patrón de fecha; si es null se usa el largo con día de la semana del idioma actual.</param>
    public static string FormatLocal(DateTimeOffset utc, TimeZoneInfo zone, string? format = null) =>
        TimeZoneInfo.ConvertTime(utc, zone)
            .ToString(format ?? AppResources.RoomMessages_DateTimeWeekdayFormat, CultureInfo.CurrentCulture);
}
