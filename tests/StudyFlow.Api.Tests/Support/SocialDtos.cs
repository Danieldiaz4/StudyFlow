namespace StudyFlow.Api.Tests;

// Réplicas de los contratos de invitaciones y amistades (v1). Las fechas se leen como DateTimeOffset
// para comparar siempre en UTC, independientemente de la zona del proceso de pruebas.

public sealed record InvitationDto(string Code, DateTimeOffset ExpiresAtUtc);

public sealed record InvitationStatusDto(bool Active, DateTimeOffset? ExpiresAtUtc);

public sealed record FriendRequestItemDto(Guid Id, Guid AccountId, string DisplayName, DateTimeOffset CreatedAtUtc);

public sealed record FriendRequestsDto(List<FriendRequestItemDto> Incoming, List<FriendRequestItemDto> Outgoing);

public sealed record FriendItemDto(Guid AccountId, string DisplayName, DateTimeOffset SinceUtc);

public sealed record FriendsDto(List<FriendItemDto> Friends);
