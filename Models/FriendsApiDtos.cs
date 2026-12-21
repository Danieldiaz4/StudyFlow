namespace StudyFlow.Models;

// Contrato HTTP de invitaciones y amistades (/api/v1, JSON camelCase). ToString no muestra códigos ni nombres para que
// nunca acaben en un registro por accidente. Los IsComplete detectan campos que faltan: el deserializador los deja en
// null o en su valor por defecto aunque el tipo no lo admita.

/// <summary>Respuesta de <c>POST /invitations</c>: el código en claro solo llega aquí.</summary>
public sealed record CreateInvitationResponse(string Code, DateTimeOffset ExpiresAtUtc)
{
    public bool IsComplete => !string.IsNullOrEmpty(Code) && ExpiresAtUtc != default;

    public override string ToString() => $"{nameof(CreateInvitationResponse)} {{ ExpiresAtUtc = {ExpiresAtUtc:O} }}";
}

/// <summary>Respuesta de <c>GET /invitations/current</c>.</summary>
public sealed record InvitationStatusResponse(bool Active, DateTimeOffset? ExpiresAtUtc)
{
    public bool IsComplete => !Active || ExpiresAtUtc is { } expires && expires != default;
}

/// <summary>Cuerpo de <c>POST /friend-requests</c>.</summary>
public sealed record SendFriendRequestRequest(string Code)
{
    public override string ToString() => nameof(SendFriendRequestRequest);
}

/// <summary>
/// Solicitud de amistad pendiente. <see cref="AccountId"/> y <see cref="DisplayName"/> son siempre de la otra persona
/// (quien la envió si es entrante; a quien se envió si es saliente).
/// </summary>
public sealed record FriendRequestItem(Guid Id, Guid AccountId, string DisplayName, DateTimeOffset CreatedAtUtc)
{
    public bool IsComplete => Id != Guid.Empty && AccountId != Guid.Empty && DisplayName is not null && CreatedAtUtc != default;

    public override string ToString() => $"{nameof(FriendRequestItem)} {{ Id = {Id} }}";
}

/// <summary>Respuesta de <c>GET /friend-requests</c>.</summary>
public sealed record FriendRequestsResponse(IReadOnlyList<FriendRequestItem> Incoming, IReadOnlyList<FriendRequestItem> Outgoing)
{
    public bool IsComplete =>
        Incoming is not null && Outgoing is not null &&
        Incoming.All(r => r is not null && r.IsComplete) && Outgoing.All(r => r is not null && r.IsComplete);

    public override string ToString() => $"{nameof(FriendRequestsResponse)} {{ Incoming = {Incoming?.Count}, Outgoing = {Outgoing?.Count} }}";
}

/// <summary>Amistad aceptada con otra persona.</summary>
public sealed record FriendItem(Guid AccountId, string DisplayName, DateTimeOffset SinceUtc)
{
    public bool IsComplete => AccountId != Guid.Empty && DisplayName is not null && SinceUtc != default;

    public override string ToString() => $"{nameof(FriendItem)} {{ AccountId = {AccountId} }}";
}

/// <summary>Respuesta de <c>GET /friends</c>.</summary>
public sealed record FriendsResponse(IReadOnlyList<FriendItem> Friends)
{
    public bool IsComplete => Friends is not null && Friends.All(f => f is not null && f.IsComplete);

    public override string ToString() => $"{nameof(FriendsResponse)} {{ Friends = {Friends?.Count} }}";
}

// Tramo C: bloqueos, reportes y privacidad.

/// <summary>Cuenta bloqueada por la cuenta vigente (<c>GET /blocks</c> y <c>PUT /blocks/{accountId}</c>).</summary>
public sealed record BlockedAccountItem(Guid AccountId, string DisplayName, DateTimeOffset BlockedAtUtc)
{
    public bool IsComplete => AccountId != Guid.Empty && DisplayName is not null && BlockedAtUtc != default;

    public override string ToString() => $"{nameof(BlockedAccountItem)} {{ AccountId = {AccountId} }}";
}

/// <summary>Respuesta de <c>GET /blocks</c> (más recientes primero).</summary>
public sealed record BlockedAccountsResponse(IReadOnlyList<BlockedAccountItem> Blocked)
{
    public bool IsComplete => Blocked is not null && Blocked.All(b => b is not null && b.IsComplete);

    public override string ToString() => $"{nameof(BlockedAccountsResponse)} {{ Blocked = {Blocked?.Count} }}";
}

/// <summary>
/// Respuesta de <c>GET /me/privacy</c> y <c>PUT /me/privacy</c>. Anulable para detectar que falta el campo (un bool
/// ausente se leería como false). Los dos ajustes de compartir automático (etapa 3) se toleran ausentes (servidor
/// anterior) y entonces valen false, su valor por defecto: nunca se comparte nada por un campo que falta.
/// </summary>
public sealed record PrivacySettingsResponse(bool? AcceptsFriendRequests, bool? AutoShareAchievements = null,
    bool? AutoShareWeeklyGoals = null)
{
    public bool IsComplete => AcceptsFriendRequests is not null;
}

/// <summary>
/// Cuerpo de <c>PUT /me/privacy</c>. Un campo null no se envía y el servidor lo deja sin cambios (los de compartir
/// automático; <see cref="AcceptsFriendRequests"/> se envía siempre porque el contrato de tramo C lo exige).
/// </summary>
public sealed record UpdatePrivacyRequest(bool? AcceptsFriendRequests, bool? AutoShareAchievements = null,
    bool? AutoShareWeeklyGoals = null);

/// <summary>
/// Cuerpo de <c>POST /reports</c>. <see cref="Reason"/> es el valor del contrato (<c>spam</c>, <c>harassment</c>...,
/// ver <see cref="ReportRules.ToApiValue"/>). <see cref="ToString"/> no muestra el comentario.
/// </summary>
public sealed record CreateReportRequest(Guid AccountId, string Reason, string? Comment)
{
    public override string ToString() => $"{nameof(CreateReportRequest)} {{ Reason = {Reason} }}";
}

/// <summary>Cuerpo de <c>POST /me/delete</c>. <see cref="ToString"/> no muestra la contraseña.</summary>
public sealed record DeleteAccountRequest(string Password)
{
    public override string ToString() => nameof(DeleteAccountRequest);
}
