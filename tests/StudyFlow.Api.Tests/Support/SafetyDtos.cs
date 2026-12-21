namespace StudyFlow.Api.Tests;

// Réplicas de los contratos de privacidad, bloqueos y reportes (tramo C). Las fechas se leen como DateTimeOffset.

public sealed record PrivacyDto(bool AcceptsFriendRequests, bool AutoShareAchievements = false, bool AutoShareWeeklyGoals = false);

public sealed record BlockedItemDto(Guid AccountId, string DisplayName, DateTimeOffset BlockedAtUtc);

public sealed record BlocksDto(List<BlockedItemDto> Blocked);
