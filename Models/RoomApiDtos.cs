namespace StudyFlow.Models;

// Contrato HTTP de las salas de estudio (etapa 5, /api/v1, JSON camelCase). Las fechas de respuesta son DateTime: si llegan
// sin zona se interpretan como UTC (SharingApiDates.AsUtc). Los IsComplete detectan campos que faltan. ToString no muestra
// códigos ni nombres visibles para que nunca acaben en un registro por accidente.

/// <summary>Valores en minúsculas (<c>snake_case</c>) de <c>status</c>, <c>endReason</c>, <c>presence</c> y <c>phase.kind</c>.</summary>
public static class RoomApiValues
{
    public static RoomStatus? ParseStatus(string? value) => value switch
    {
        "lobby" => RoomStatus.Lobby,
        "running" => RoomStatus.Running,
        "paused" => RoomStatus.Paused,
        "ended" => RoomStatus.Ended,
        _ => null
    };

    public static RoomEndReason? ParseEndReason(string? value) => value switch
    {
        "completed" => RoomEndReason.Completed,
        "organizer_ended" => RoomEndReason.OrganizerEnded,
        "organizer_left" => RoomEndReason.OrganizerLeft,
        "expired" => RoomEndReason.Expired,
        _ => null
    };

    /// <summary>Estado de conexión; uno desconocido se muestra como <see cref="RoomPresence.Disconnected"/>.</summary>
    public static RoomPresence ParsePresence(string? value) => value switch
    {
        "studying" => RoomPresence.Studying,
        "resting" => RoomPresence.Resting,
        "waiting" => RoomPresence.Waiting,
        _ => RoomPresence.Disconnected
    };

    public static RoomPhaseKind ParsePhaseKind(string? value) => value switch
    {
        "study" => RoomPhaseKind.Study,
        "break" => RoomPhaseKind.Break,
        _ => RoomPhaseKind.None
    };
}

/// <summary>Cuerpo de <c>POST /rooms</c>.</summary>
public sealed record CreateRoomRequest(int StudyMinutes, int BreakMinutes, int Blocks);

/// <summary>Cuerpo de <c>POST /rooms/join</c> (código ya normalizado).</summary>
public sealed record JoinRoomRequest(string Code)
{
    public override string ToString() => $"{nameof(JoinRoomRequest)} {{ Code = *** }}";
}

/// <summary>Tramo en marcha de la sala.</summary>
public sealed record RoomRunDto(DateTime StartUtc, DateTime? EndUtc);

/// <summary>Fase calculada por el servidor en <c>serverNowUtc</c> (la app la recalcula entre consultas).</summary>
public sealed record RoomPhaseDto(string Kind, int Block, int RemainingSeconds, int RoomElapsedSeconds, int TotalSeconds);

/// <summary>Participante dentro de la sala. Nunca trae el correo.</summary>
public sealed record RoomParticipantDto(
    Guid AccountId,
    string DisplayName,
    bool IsOrganizer,
    bool IsMe,
    string Presence,
    DateTime JoinedAtUtc)
{
    public bool IsComplete => AccountId != Guid.Empty && DisplayName is not null && JoinedAtUtc != default;

    public override string ToString() =>
        $"{nameof(RoomParticipantDto)} {{ AccountId = {AccountId}, IsOrganizer = {IsOrganizer}, IsMe = {IsMe}, Presence = {Presence} }}";
}

/// <summary>Respuesta de todos los endpoints de salas. <see cref="Code"/> solo viaja al crear la sala y al regenerarlo.</summary>
public sealed record RoomDto(
    Guid Id,
    string Status,
    string? EndReason,
    int StudyMinutes,
    int BreakMinutes,
    int Blocks,
    DateTime CreatedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? EndedAtUtc,
    DateTime CodeExpiresAtUtc,
    string? Code,
    bool IsOrganizer,
    DateTime ServerNowUtc,
    IReadOnlyList<RoomRunDto> Runs,
    RoomPhaseDto? Phase,
    IReadOnlyList<RoomParticipantDto> Participants)
{
    public bool IsComplete =>
        Id != Guid.Empty && !string.IsNullOrEmpty(Status) && CreatedAtUtc != default && ServerNowUtc != default &&
        StudyMinutes > 0 && BreakMinutes >= 0 && Blocks > 0 &&
        Runs is not null && Runs.All(r => r is not null && r.StartUtc != default) &&
        Participants is not null && Participants.All(p => p is not null && p.IsComplete);

    public override string ToString() =>
        $"{nameof(RoomDto)} {{ Id = {Id}, Status = {Status}, EndReason = {EndReason}, Runs = {Runs?.Count}, Participants = {Participants?.Count}, HasCode = {Code is not null} }}";
}
