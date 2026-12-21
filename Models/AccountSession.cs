namespace StudyFlow.Models;

/// <summary>
/// Sesión de cuenta guardada en <c>SecureStorage</c>, nunca en SQLite: así no viaja en las copias de la BD que exporta
/// la app. En Android, el archivo de SecureStorage se excluye además de la copia automática del sistema
/// (<c>Platforms/Android/Resources/xml/</c>); sin esa exclusión sí se copiaría, aunque cifrado con una llave del
/// Keystore que no se restaura.
/// <see cref="ToString"/> no muestra el email ni los tokens. Una sesión guardada antes de existir
/// <see cref="EmailConfirmed"/> se lee con ese campo a false y sigue siendo válida.
/// </summary>
public sealed record AccountSession(
    Guid AccountId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    string RefreshToken,
    bool EmailConfirmed = false)
{
    public bool IsComplete =>
        AccountId != Guid.Empty && !string.IsNullOrEmpty(Email) && DisplayName is not null &&
        !string.IsNullOrEmpty(AccessToken) && !string.IsNullOrEmpty(RefreshToken);

    public AccountInfo ToInfo() => new(AccountId, Email, DisplayName, EmailConfirmed);

    public static AccountSession From(AuthResponse response) => new(
        response.AccountId, response.Email, response.DisplayName,
        response.AccessToken, response.AccessTokenExpiresAtUtc, response.RefreshToken, response.EmailConfirmed);

    public override string ToString() => $"{nameof(AccountSession)} {{ AccessTokenExpiresAtUtc = {AccessTokenExpiresAtUtc:O} }}";
}
