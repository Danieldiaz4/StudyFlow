namespace StudyFlow.Models;

// Contrato HTTP de los retos cooperativos (etapa 4, /api/v1, JSON camelCase). Las fechas de respuesta son DateTime: si
// llegan sin zona se interpretan como UTC (SharingApiDates.AsUtc). Los IsComplete detectan campos que faltan: el
// deserializador los deja en null o en su valor por defecto aunque el tipo no lo admita. ToString no muestra títulos ni
// nombres visibles para que nunca acaben en un registro por accidente.

/// <summary>Valores en minúsculas (<c>snake_case</c>) de <c>status</c>, <c>state</c> y <c>cancelReason</c>.</summary>
public static class ChallengeApiValues
{
    /// <summary>Estado del reto, o null si el servidor envía uno que esta versión de la app no conoce.</summary>
    public static ChallengeStatus? ParseStatus(string? value) => value switch
    {
        "pending" => ChallengeStatus.Pending,
        "active" => ChallengeStatus.Active,
        "grading" => ChallengeStatus.Grading,
        "succeeded" => ChallengeStatus.Succeeded,
        "failed" => ChallengeStatus.Failed,
        "cancelled" => ChallengeStatus.Cancelled,
        _ => null
    };

    /// <summary>Estado de un participante, o null si es desconocido.</summary>
    public static ChallengeParticipantState? ParseParticipantState(string? value) => value switch
    {
        "invited" => ChallengeParticipantState.Invited,
        "active" => ChallengeParticipantState.Active,
        "declined" => ChallengeParticipantState.Declined,
        "left" => ChallengeParticipantState.Left,
        "revoked" => ChallengeParticipantState.Revoked,
        _ => null
    };

    /// <summary>Motivo de cancelación, o null si no hay o es desconocido.</summary>
    public static ChallengeCancelReason? ParseCancelReason(string? value) => value switch
    {
        "organizer_left" => ChallengeCancelReason.OrganizerLeft,
        "not_enough_participants" => ChallengeCancelReason.NotEnoughParticipants,
        "no_active_participants" => ChallengeCancelReason.NoActiveParticipants,
        _ => null
    };
}

/// <summary>Cuerpo de <c>POST /challenges</c>. <see cref="StartDate"/> viaja como <c>yyyy-MM-dd</c>.</summary>
public sealed record CreateChallengeRequest(
    string Title,
    DateOnly StartDate,
    string TimeZoneId,
    int GoalMinutes,
    IReadOnlyList<Guid> InviteeIds)
{
    public override string ToString() =>
        $"{nameof(CreateChallengeRequest)} {{ StartDate = {StartDate:yyyy-MM-dd}, TimeZoneId = {TimeZoneId}, Invitees = {InviteeIds?.Count} }}";
}

/// <summary>Cuerpo de <c>POST /challenges/{id}/invitations</c>.</summary>
public sealed record InviteToChallengeRequest(IReadOnlyList<Guid> AccountIds);

/// <summary>Cuerpo de <c>POST /challenges/{id}/accept</c> y de <c>PUT /challenges/{id}/goal</c>.</summary>
public sealed record ChallengeGoalRequest(int GoalMinutes);

/// <summary>Una sesión local que toca el periodo del reto (el servidor calcula la parte que cuenta).</summary>
/// <param name="StartedAtUtc">Con <c>Kind = Utc</c> (se serializa con «Z»).</param>
public sealed record ContributionSessionDto(Guid SessionId, DateTime StartedAtUtc, int DurationSeconds);

/// <summary>Cuerpo de <c>PUT /challenges/{id}/contributions/{deviceId}</c>: el conjunto completo de este dispositivo (≤ 500).</summary>
public sealed record PutContributionsRequest(IReadOnlyList<ContributionSessionDto> Sessions)
{
    public override string ToString() => $"{nameof(PutContributionsRequest)} {{ Sessions = {Sessions?.Count} }}";
}

/// <summary>Respuesta de <c>PUT /challenges/{id}/contributions/{deviceId}</c>: segundos contados del participante.</summary>
public sealed record ContributionsResponse(int? CountedSeconds)
{
    public bool IsComplete => CountedSeconds is >= 0;
}

/// <summary>Elemento de <c>GET /challenges</c>.</summary>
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
    string? OrganizerName,
    bool EarnedBadge)
{
    public bool IsComplete =>
        Id != Guid.Empty && Title is not null && !string.IsNullOrEmpty(Status) && !string.IsNullOrEmpty(MyState) &&
        !string.IsNullOrEmpty(TimeZoneId) && StartUtc != default && EndUtc != default && SubmissionClosesUtc != default &&
        MySeconds >= 0 && ActiveCount >= 0 && MetCount >= 0;

    public override string ToString() => $"{nameof(ChallengeSummaryDto)} {{ Id = {Id}, Status = {Status}, MyState = {MyState} }}";
}

/// <summary>Respuesta de <c>GET /challenges</c>.</summary>
public sealed record ChallengesResponse(IReadOnlyList<ChallengeSummaryDto> Items)
{
    public bool IsComplete => Items is not null && Items.All(i => i is not null && i.IsComplete);

    public override string ToString() => $"{nameof(ChallengesResponse)} {{ Items = {Items?.Count} }}";
}

/// <summary>Participante de un reto. Nunca trae el correo: solo <see cref="AccountId"/> y <see cref="DisplayName"/>.</summary>
/// <param name="AccountId">null si la cuenta se eliminó tras consolidarse el reto.</param>
public sealed record ParticipantDto(
    Guid? AccountId,
    string DisplayName,
    string State,
    int? GoalMinutes,
    int CountedSeconds,
    bool Met,
    bool IsOrganizer,
    bool IsMe)
{
    public bool IsComplete => DisplayName is not null && !string.IsNullOrEmpty(State) && CountedSeconds >= 0;

    public override string ToString() => $"{nameof(ParticipantDto)} {{ AccountId = {AccountId}, State = {State}, IsMe = {IsMe} }}";
}

/// <summary>Respuesta con el detalle de un reto: los campos del resumen más fecha de inicio, motivo, provisional y participantes.</summary>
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
    string? OrganizerName,
    bool EarnedBadge,
    DateOnly StartDate,
    string? CancelReason,
    bool IsProvisional,
    IReadOnlyList<ParticipantDto> Participants)
{
    public bool IsComplete =>
        Id != Guid.Empty && Title is not null && !string.IsNullOrEmpty(Status) && !string.IsNullOrEmpty(MyState) &&
        !string.IsNullOrEmpty(TimeZoneId) && StartUtc != default && EndUtc != default && SubmissionClosesUtc != default &&
        StartDate != default && MySeconds >= 0 && ActiveCount >= 0 && MetCount >= 0 &&
        Participants is not null && Participants.All(p => p is not null && p.IsComplete);

    /// <summary>Los campos comunes con <see cref="ChallengeSummaryDto"/>.</summary>
    public ChallengeSummaryDto ToSummaryDto() => new(Id, Title, Status, StartUtc, EndUtc, SubmissionClosesUtc, TimeZoneId,
        MyState, MyGoalMinutes, MySeconds, ActiveCount, MetCount, IsOrganizer, OrganizerName, EarnedBadge);

    public override string ToString() =>
        $"{nameof(ChallengeDto)} {{ Id = {Id}, Status = {Status}, MyState = {MyState}, Participants = {Participants?.Count} }}";
}
