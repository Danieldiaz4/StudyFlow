using System.Text;
using Microsoft.Extensions.Options;

namespace StudyFlow.Api.Options;

/// <summary>Configuración de los tokens de acceso (sección <c>Jwt</c>).</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public const int MinSigningKeyBytes = 32;

    /// <summary>
    /// Prefijo de la clave pública de <c>appsettings.Development.json</c> (está en el repositorio).
    /// Cualquier clave que empiece así se rechaza fuera de <c>Development</c>.
    /// </summary>
    public const string DevelopmentSigningKeyPrefix = "SOLO-DESARROLLO";

    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
}

/// <summary>Configuración de los tokens de refresco (sección <c>RefreshTokens</c>).</summary>
public sealed class RefreshTokenOptions
{
    public const string SectionName = "RefreshTokens";

    /// <summary>Vigencia de cada token; se renueva en cada rotación (caducidad deslizante).</summary>
    public int LifetimeDays { get; set; } = 60;

    /// <summary>Vida máxima de una familia (dispositivo) desde el acceso que la creó, aunque se siga usando.</summary>
    public int MaxFamilyLifetimeDays { get; set; } = 180;
}

/// <summary>Valida al arrancar que la configuración JWT es utilizable.</summary>
internal sealed class JwtOptionsValidator(IHostEnvironment environment) : IValidateOptions<JwtOptions>
{
    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            failures.Add("Falta 'Jwt:SigningKey'. Configúrala como secreto (p. ej. variable de entorno 'Jwt__SigningKey').");
        }
        else if (Encoding.UTF8.GetByteCount(options.SigningKey) < JwtOptions.MinSigningKeyBytes)
        {
            failures.Add($"'Jwt:SigningKey' debe tener al menos {JwtOptions.MinSigningKeyBytes} bytes.");
        }
        else if (!environment.IsDevelopment()
            && options.SigningKey.StartsWith(JwtOptions.DevelopmentSigningKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add(
                $"'Jwt:SigningKey' es la clave pública de desarrollo y no puede usarse en el entorno '{environment.EnvironmentName}'. " +
                "Configura una clave secreta propia (p. ej. variable de entorno 'Jwt__SigningKey' o Key Vault).");
        }

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            failures.Add("Falta 'Jwt:Issuer'.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            failures.Add("Falta 'Jwt:Audience'.");
        }

        if (options.AccessTokenMinutes is < 1 or > 1440)
        {
            failures.Add("'Jwt:AccessTokenMinutes' debe estar entre 1 y 1440.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

internal sealed class RefreshTokenOptionsValidator : IValidateOptions<RefreshTokenOptions>
{
    public ValidateOptionsResult Validate(string? name, RefreshTokenOptions options)
    {
        var failures = new List<string>();

        if (options.LifetimeDays is < 1 or > 365)
        {
            failures.Add("'RefreshTokens:LifetimeDays' debe estar entre 1 y 365.");
        }

        if (options.MaxFamilyLifetimeDays is < 1 or > 3650)
        {
            failures.Add("'RefreshTokens:MaxFamilyLifetimeDays' debe estar entre 1 y 3650.");
        }
        else if (options.MaxFamilyLifetimeDays < options.LifetimeDays)
        {
            failures.Add("'RefreshTokens:MaxFamilyLifetimeDays' no puede ser menor que 'RefreshTokens:LifetimeDays'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
