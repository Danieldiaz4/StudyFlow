namespace StudyFlow.Models;

/// <summary>
/// Amistades y solicitudes pendientes de la cuenta vigente. Amigos ordenados por nombre; solicitudes, de la más reciente
/// a la más antigua. Solo vive en memoria (nunca en SQLite ni en Preferences/SecureStorage).
/// </summary>
/// <param name="RetrievedAtUtc">Momento en que se consultó el servidor por última vez.</param>
public sealed record FriendsSummary(
    IReadOnlyList<FriendItem> Friends,
    IReadOnlyList<FriendRequestItem> Incoming,
    IReadOnlyList<FriendRequestItem> Outgoing,
    DateTimeOffset RetrievedAtUtc)
{
    /// <summary>true si sale de la caché en memoria (sin consultar el servidor en esta llamada).</summary>
    public bool IsFromCache { get; init; }

    public bool IsEmpty => Friends.Count == 0 && Incoming.Count == 0 && Outgoing.Count == 0;

    public override string ToString() =>
        $"{nameof(FriendsSummary)} {{ Friends = {Friends.Count}, Incoming = {Incoming.Count}, Outgoing = {Outgoing.Count}, IsFromCache = {IsFromCache} }}";
}

/// <summary>
/// Estado de la invitación de la cuenta. <see cref="Code"/> solo se conoce si se creó en esta ejecución de la app con esta
/// cuenta y sigue vigente: el servidor solo lo devuelve al crearlo. <see cref="ToString"/> no muestra el código.
/// </summary>
public sealed record InvitationState(bool IsActive, DateTimeOffset? ExpiresAtUtc, string? Code)
{
    public static readonly InvitationState Inactive = new(false, null, null);

    /// <summary>true si se puede volver a mostrar o compartir el código.</summary>
    public bool HasCode => IsActive && Code is not null;

    public override string ToString() =>
        $"{nameof(InvitationState)} {{ IsActive = {IsActive}, ExpiresAtUtc = {ExpiresAtUtc:O}, HasCode = {HasCode} }}";
}
