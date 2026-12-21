namespace StudyFlow.Api.Contracts;

// Contrato v1 (congelado): la app MAUI consume estos DTOs tal cual, en JSON camelCase.
// Las propiedades de entrada son anulables para poder validar cuerpos incompletos con 400.
// Los campos añadidos después (p. ej. emailConfirmed) son aditivos: la app trata su ausencia como el valor por defecto.

public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName, string? DeviceName);

public sealed record LoginRequest(string? Email, string? Password, string? DeviceName);

public sealed record RefreshRequest(string? RefreshToken);

public sealed record LogoutRequest(string? RefreshToken);

public sealed record AuthResponse(
    Guid AccountId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    bool EmailConfirmed);

public sealed record UpdateMeRequest(string? DisplayName);

public sealed record MeResponse(Guid AccountId, string Email, string DisplayName, bool EmailConfirmed);

/// <summary>Cuerpo de <c>POST /auth/password-reset</c>.</summary>
public sealed record PasswordResetRequest(string? Email);

/// <summary>Cuerpo de <c>POST /auth/password-reset/confirm</c>.</summary>
public sealed record PasswordResetConfirmRequest(string? Email, string? Code, string? NewPassword);

/// <summary>Cuerpo de <c>POST /me/email-confirmation/confirm</c>.</summary>
public sealed record ConfirmEmailRequest(string? Code);
