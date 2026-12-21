namespace StudyFlow.Api.Contracts;

// Contrato v1 (congelado): invitaciones, solicitudes y amistades. JSON camelCase.
// Nunca se expone el email de otra cuenta: solo su accountId y su displayName.

/// <summary>Código recién creado: es la única vez que se devuelve en claro.</summary>
public sealed record CreateInvitationResponse(string Code, DateTime ExpiresAtUtc);

/// <summary>Estado del código de la cuenta; <c>active = false</c> y fecha nula si no hay, se revocó o caducó.</summary>
public sealed record InvitationStatusResponse(bool Active, DateTime? ExpiresAtUtc);

public sealed record CreateFriendRequestRequest(string? Code);

/// <summary>Solicitud pendiente; <c>accountId</c> y <c>displayName</c> son de la otra persona.</summary>
public sealed record FriendRequestItem(Guid Id, Guid AccountId, string DisplayName, DateTime CreatedAtUtc);

public sealed record FriendRequestsResponse(IReadOnlyList<FriendRequestItem> Incoming, IReadOnlyList<FriendRequestItem> Outgoing);

public sealed record FriendItem(Guid AccountId, string DisplayName, DateTime SinceUtc);

public sealed record FriendsResponse(IReadOnlyList<FriendItem> Friends);
