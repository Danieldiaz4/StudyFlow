namespace StudyFlow.Models;

// Contrato HTTP de la API (/api/v1, JSON camelCase). Los que llevan secretos ocultan sus valores en ToString
// para que nunca acaben en un registro por accidente.

/// <summary>Cuerpo de <c>POST /auth/register</c>. <see cref="DeviceName"/> no se envía en esta etapa (null).</summary>
public sealed record RegisterRequest(string Email, string Password, string DisplayName, string? DeviceName = null)
{
    public override string ToString() => nameof(RegisterRequest);
}

/// <summary>Cuerpo de <c>POST /auth/login</c>.</summary>
public sealed record LoginRequest(string Email, string Password, string? DeviceName = null)
{
    public override string ToString() => nameof(LoginRequest);
}

/// <summary>Cuerpo de <c>POST /auth/refresh</c> y <c>POST /auth/logout</c>.</summary>
public sealed record RefreshTokenRequest(string RefreshToken)
{
    public override string ToString() => nameof(RefreshTokenRequest);
}

/// <summary>Cuerpo de <c>PUT /me</c>.</summary>
public sealed record UpdateProfileRequest(string DisplayName);

/// <summary>Cuerpo de <c>POST /auth/password-reset</c>: pide un código de recuperación para ese correo.</summary>
public sealed record PasswordResetRequest(string Email)
{
    public override string ToString() => nameof(PasswordResetRequest);
}

/// <summary>Cuerpo de <c>POST /auth/password-reset/confirm</c>: cambia la contraseña con el código recibido.</summary>
public sealed record PasswordResetConfirmRequest(string Email, string Code, string NewPassword)
{
    public override string ToString() => nameof(PasswordResetConfirmRequest);
}

/// <summary>Cuerpo de <c>POST /me/email-confirmation/confirm</c>.</summary>
public sealed record ConfirmEmailRequest(string Code)
{
    public override string ToString() => nameof(ConfirmEmailRequest);
}

/// <summary>
/// Respuesta de alta, acceso y renovación. <see cref="EmailConfirmed"/> es aditivo: si falta en el JSON, vale false.
/// </summary>
public sealed record AuthResponse(
    Guid AccountId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    string RefreshToken,
    bool EmailConfirmed = false)
{
    /// <summary>El deserializador deja null los campos que falten aunque el tipo no lo admita.</summary>
    public bool IsComplete =>
        AccountId != Guid.Empty && !string.IsNullOrEmpty(Email) && DisplayName is not null &&
        !string.IsNullOrEmpty(AccessToken) && !string.IsNullOrEmpty(RefreshToken);

    public override string ToString() => $"{nameof(AuthResponse)} {{ AccessTokenExpiresAtUtc = {AccessTokenExpiresAtUtc:O} }}";
}

/// <summary>
/// Respuesta (<c>MeResponse</c>) de <c>GET /me</c>, <c>PUT /me</c> y <c>POST /me/email-confirmation/confirm</c>.
/// Si falta <see cref="EmailConfirmed"/> en el JSON, vale false.
/// </summary>
public sealed record AccountProfileResponse(Guid AccountId, string Email, string DisplayName, bool EmailConfirmed = false)
{
    public bool IsComplete => AccountId != Guid.Empty && !string.IsNullOrEmpty(Email) && DisplayName is not null;

    public override string ToString() => nameof(AccountProfileResponse);
}

/// <summary><c>application/problem+json</c> con las extensiones <c>code</c> y <c>errors</c> de la API.</summary>
public sealed class ApiProblemResponse
{
    public string? Title { get; set; }
    public int? Status { get; set; }
    public string? Code { get; set; }
    public Dictionary<string, string[]>? Errors { get; set; }
}
