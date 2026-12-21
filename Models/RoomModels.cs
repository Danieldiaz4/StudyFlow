namespace StudyFlow.Models;

public enum RoomStatus
{
    /// <summary>Creada y sin iniciar.</summary>
    Lobby,
    Running,
    Paused,
    Ended
}

public enum RoomEndReason
{
    /// <summary>Se acabó el plan.</summary>
    Completed,
    OrganizerEnded,
    OrganizerLeft,
    Expired
}

/// <summary>Estado que ven los demás de un participante.</summary>
public enum RoomPresence
{
    Studying,
    Resting,
    /// <summary>En <c>lobby</c> o en pausa.</summary>
    Waiting,
    /// <summary>Sin latido en los últimos 30 s.</summary>
    Disconnected
}

/// <summary>Participante dentro de la sala (organizador primero y después por orden de entrada).</summary>
public sealed record RoomParticipant(Guid AccountId, string DisplayName, bool IsOrganizer, bool IsMe, RoomPresence Presence,
    DateTimeOffset JoinedAtUtc)
{
    public override string ToString() => $"{nameof(RoomParticipant)} {{ AccountId = {AccountId}, IsMe = {IsMe}, Presence = {Presence} }}";
}

/// <summary>
/// Último estado conocido de la sala en la que está la persona. Las fechas son UTC del servidor. La fase en curso no va aquí:
/// se calcula al momento con <c>IRoomsService.CurrentPhase</c> (corrige el desfase de reloj).
/// </summary>
/// <param name="Code">Código en claro: solo lo conoce el organizador tras crear la sala o regenerarlo (en memoria, no se guarda).</param>
/// <param name="Runs">Tramos en marcha (el último puede estar abierto).</param>
public sealed record RoomState(
    Guid Id,
    RoomStatus Status,
    RoomEndReason? EndReason,
    RoomPlan Plan,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    DateTimeOffset CodeExpiresAtUtc,
    string? Code,
    bool IsOrganizer,
    IReadOnlyList<RoomInterval> Runs,
    IReadOnlyList<RoomParticipant> Participants)
{
    /// <summary>Objetivo local al que se apunta el estudio; null si la sala no se sigue en este dispositivo (p. ej. se entró desde otro).</summary>
    public string? GoalId { get; init; }

    /// <summary>
    /// true si el estado sale de la copia local (tras reiniciar la app, antes de la primera respuesta del servidor): no hay
    /// participantes y el estado se deduce de los tramos.
    /// </summary>
    public bool IsFromCache { get; init; }

    public bool IsEnded => Status == RoomStatus.Ended;

    /// <summary>El organizador puede iniciar: sala en <c>lobby</c> con al menos 2 participantes dentro.</summary>
    public bool CanStart => IsOrganizer && Status == RoomStatus.Lobby && Participants.Count >= RoomLimits.MinParticipants;

    public override string ToString() =>
        $"{nameof(RoomState)} {{ Id = {Id}, Status = {Status}, EndReason = {EndReason}, Participants = {Participants.Count}, IsFromCache = {IsFromCache} }}";
}

/// <summary>Límites de la sala del contrato (los aplica el servidor).</summary>
public static class RoomLimits
{
    public const int MinParticipants = 2;
    public const int MaxParticipants = 6;
    /// <summary>El servidor caduca una sala en <c>lobby</c> a las 24 h de crearla.</summary>
    public static readonly TimeSpan LobbyMaxAge = TimeSpan.FromHours(24);
    /// <summary>El servidor caduca una sala iniciada a las 6 h de <c>StartedAtUtc</c>.</summary>
    public static readonly TimeSpan StartedMaxAge = TimeSpan.FromHours(6);
    /// <summary>Margen sobre las caducidades del servidor para el límite local (desfase de reloj, tramos sin conocer).</summary>
    public static readonly TimeSpan OfflineExpiryMargin = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Límite local de una participación que no se puede consultar (sin red ni servidor): el del servidor más
    /// <see cref="OfflineExpiryMargin"/>. Sin tramos conocidos, <paramref name="joinedAtUtc"/> + 24 h; con tramos, el inicio del
    /// primero + 6 h. Con red manda siempre el servidor.
    /// </summary>
    public static DateTime OfflineExpiry(DateTime joinedAtUtc, IReadOnlyList<RoomInterval> runs) =>
        (runs.Count > 0 ? runs[0].StartUtc + StartedMaxAge : joinedAtUtc + LobbyMaxAge) + OfflineExpiryMargin;
}

/// <summary>Por qué se cerró la participación local en la sala.</summary>
public enum RoomFinishReason
{
    /// <summary>La persona salió.</summary>
    Left,
    /// <summary>La sala terminó (ver <see cref="RoomFinishSummary.EndReason"/>).</summary>
    RoomEnded,
    /// <summary>El servidor ya no la muestra (expulsión o sala desaparecida: 404).</summary>
    NotAvailable,
    /// <summary>Se cerró sesión o se cambió de cuenta.</summary>
    AccountChanged,
    /// <summary>Sin poder consultar al servidor, la participación superó el límite local (<see cref="RoomLimits.OfflineExpiry"/>).</summary>
    Stale
}

/// <summary>Resumen de la participación local cerrada: «Sala terminada · has estudiado X min en “objetivo”».</summary>
/// <param name="Session">Sesión guardada en el historial; null si no se estudió nada (no se guarda).</param>
public sealed record RoomFinishSummary(Guid RoomId, string GoalId, TimeSpan Studied, StudySession? Session,
    RoomFinishReason Reason, RoomEndReason? EndReason)
{
    public int StudiedMinutes => (int)Studied.TotalMinutes;
}
