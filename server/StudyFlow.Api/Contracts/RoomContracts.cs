namespace StudyFlow.Api.Contracts;

// Contrato v1: salas de estudio con Pomodoro compartido (etapa 5, docs/StudyFlow-Social-Etapa-5-Contrato.md).
// JSON camelCase; fechas en UTC ISO 8601; enums como cadenas snake_case en minúsculas.
// Las propiedades de entrada son anulables para poder validar cuerpos incompletos con 400.
// Nunca se expone el email ni nada del estudio local (objetivos, títulos, notas o minutos).

/// <summary>Valores del campo <c>status</c> de una sala.</summary>
public static class RoomStatuses
{
    public const string Lobby = "lobby";
    public const string Running = "running";
    public const string Paused = "paused";
    public const string Ended = "ended";
}

/// <summary>Valores del campo <c>endReason</c>.</summary>
public static class RoomEndReasons
{
    public const string Completed = "completed";
    public const string OrganizerEnded = "organizer_ended";
    public const string OrganizerLeft = "organizer_left";
    public const string Expired = "expired";
}

/// <summary>Valores del campo <c>phase.kind</c>.</summary>
public static class RoomPhaseKinds
{
    public const string Study = "study";
    public const string Break = "break";
    public const string None = "none";
}

/// <summary>Valores del campo <c>presence</c> de un participante.</summary>
public static class RoomPresences
{
    public const string Studying = "studying";
    public const string Resting = "resting";
    public const string Waiting = "waiting";
    public const string Disconnected = "disconnected";
}

public sealed record CreateRoomRequest(int? StudyMinutes, int? BreakMinutes, int? Blocks);

public sealed record JoinRoomRequest(string? Code);

/// <summary>Tramo en marcha <c>[startUtc, endUtc)</c>; <c>endUtc</c> nulo si sigue abierto.</summary>
public sealed record RoomRunDto(DateTime StartUtc, DateTime? EndUtc);

/// <summary>
/// Fase calculada a la hora <c>serverNowUtc</c>. <c>block</c> empieza en 1 (0 con <c>kind</c> <c>none</c>).
/// <c>remainingSeconds</c> es lo que queda de la fase (redondeado hacia arriba); <c>roomElapsedSeconds</c>, el tiempo de
/// sala (suma de tramos, redondeado hacia abajo); <c>totalSeconds</c>, la duración del plan.
/// </summary>
public sealed record RoomPhaseDto(string Kind, int Block, int RemainingSeconds, int RoomElapsedSeconds, int TotalSeconds);

/// <summary>Participante dentro de la sala. Orden: organizador primero y luego por <c>joinedAtUtc</c>.</summary>
public sealed record RoomParticipantDto(
    Guid AccountId,
    string DisplayName,
    bool IsOrganizer,
    bool IsMe,
    string Presence,
    DateTime JoinedAtUtc);

/// <summary>
/// Sala vista por la cuenta. <c>code</c> solo viaja en las respuestas que lo crean (crear y regenerar); en las demás
/// es <c>null</c>.
/// </summary>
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
    RoomPhaseDto Phase,
    IReadOnlyList<RoomParticipantDto> Participants);
