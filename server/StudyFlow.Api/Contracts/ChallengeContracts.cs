namespace StudyFlow.Api.Contracts;

// Contrato v1: retos cooperativos (etapa 4, docs/StudyFlow-Social-Etapa-4-Contrato.md). JSON camelCase.
// Las propiedades de entrada son anulables para poder validar cuerpos incompletos con 400.
// Nunca se expone el email: de cada persona solo su accountId y su displayName.

/// <summary>Valores del campo <c>status</c> de un reto.</summary>
public static class ChallengeStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Grading = "grading";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>Valores del campo <c>state</c> (y <c>myState</c>) de un participante.</summary>
public static class ChallengeParticipantStates
{
    public const string Invited = "invited";
    public const string Active = "active";
    public const string Declined = "declined";
    public const string Left = "left";
    public const string Revoked = "revoked";
}

/// <summary>Valores del campo <c>cancelReason</c>.</summary>
public static class ChallengeCancelReasons
{
    public const string OrganizerLeft = "organizer_left";
    public const string NotEnoughParticipants = "not_enough_participants";
    public const string NoActiveParticipants = "no_active_participants";
}

/// <summary><c>startDate</c> en <c>yyyy-MM-dd</c>; <c>timeZoneId</c> IANA.</summary>
public sealed record CreateChallengeRequest(
    string? Title,
    string? StartDate,
    string? TimeZoneId,
    int? GoalMinutes,
    IReadOnlyList<Guid>? InviteeIds);

public sealed record InviteToChallengeRequest(IReadOnlyList<Guid>? AccountIds);

public sealed record ChallengeGoalRequest(int? GoalMinutes);

public sealed record ChallengeSessionRequest(Guid? SessionId, DateTime? StartedAtUtc, int? DurationSeconds);

public sealed record ChallengeContributionsRequest(IReadOnlyList<ChallengeSessionRequest?>? Sessions);

/// <summary>Segundos del participante contados en el reto (unión de sesiones, recortada al periodo).</summary>
public sealed record ChallengeContributionsResponse(int CountedSeconds);

/// <summary>
/// Resumen para la lista. <c>myGoalMinutes</c> es <c>null</c> en una invitación sin aceptar. <c>organizerName</c> es
/// cadena vacía si el organizador borró su cuenta antes de consolidarse el reto.
/// </summary>
public sealed record ChallengeSummaryDto(
    Guid Id,
    string Title,
    string Status,
    DateTime StartUtc,
    DateTime EndUtc,
    DateTime SubmissionClosesUtc,
    string TimeZoneId,
    string MyState,
    int? MyGoalMinutes,
    int MySeconds,
    int ActiveCount,
    int MetCount,
    bool IsOrganizer,
    string OrganizerName,
    bool EarnedBadge);

public sealed record ChallengesResponse(IReadOnlyList<ChallengeSummaryDto> Items);

/// <summary>
/// Participante. Orden estable: organizador primero y luego por <c>JoinedAtUtc</c>/<c>InvitedAtUtc</c> (nunca por
/// minutos). <c>accountId</c> es <c>null</c> si la cuenta se borró tras consolidarse el reto.
/// </summary>
public sealed record ParticipantDto(
    Guid? AccountId,
    string DisplayName,
    string State,
    int? GoalMinutes,
    int CountedSeconds,
    bool Met,
    bool IsOrganizer,
    bool IsMe);

/// <summary>Campos de <see cref="ChallengeSummaryDto"/> más el detalle.</summary>
public sealed record ChallengeDto(
    Guid Id,
    string Title,
    string Status,
    DateTime StartUtc,
    DateTime EndUtc,
    DateTime SubmissionClosesUtc,
    string TimeZoneId,
    string MyState,
    int? MyGoalMinutes,
    int MySeconds,
    int ActiveCount,
    int MetCount,
    bool IsOrganizer,
    string OrganizerName,
    bool EarnedBadge,
    DateOnly StartDate,
    string? CancelReason,
    bool IsProvisional,
    IReadOnlyList<ParticipantDto> Participants);
