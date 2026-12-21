namespace StudyFlow.Api.Tests;

// Réplicas de los contratos v1 de la API. Se leen con JsonSerializerOptions.Web (camelCase).

public sealed record AuthResponseDto(
    Guid AccountId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    bool EmailConfirmed);

public sealed record MeDto(Guid AccountId, string Email, string DisplayName, bool EmailConfirmed);
