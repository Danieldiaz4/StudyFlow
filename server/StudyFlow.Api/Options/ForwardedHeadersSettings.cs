using Microsoft.Extensions.Options;

namespace StudyFlow.Api.Options;

/// <summary>
/// Cabeceras reenviadas por el proxy (sección <c>ForwardedHeaders</c>). Pensado para Azure App Service,
/// cuyo front-end añade la IP del cliente al final de <c>X-Forwarded-For</c> y el esquema en
/// <c>X-Forwarded-Proto</c>. Desactivado, se ignoran esas cabeceras y se usa la IP de la conexión.
/// </summary>
/// <remarks>
/// Activarlo sin un proxy de confianza delante permite a cualquier cliente suplantar su IP (y eludir el
/// límite de peticiones) enviando su propia cabecera <c>X-Forwarded-For</c>.
/// Si <c>ForwardedHeaders:Enabled</c> no está definido, se activa solo en Azure App Service (ver
/// <see cref="Resolve"/>); un valor explícito siempre manda.
/// </remarks>
public sealed class ForwardedHeadersSettings
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>Clave completa del ajuste explícito.</summary>
    public const string EnabledKey = SectionName + ":Enabled";

    /// <summary>Variable de entorno que Azure App Service define en todas sus instancias.</summary>
    public const string AppServiceSiteNameKey = "WEBSITE_SITE_NAME";

    public bool Enabled { get; set; }

    /// <summary>Número de proxies de confianza delante de la API (App Service: 1).</summary>
    public int ForwardLimit { get; set; } = 1;

    /// <summary>
    /// Decide de dónde sale <see cref="Enabled"/>: del valor explícito si existe; si no, de la detección de
    /// Azure App Service (<c>WEBSITE_SITE_NAME</c>, leída de <see cref="IConfiguration"/>, donde ya entran
    /// las variables de entorno).
    /// </summary>
    public static ForwardedHeadersDecision Resolve(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (!string.IsNullOrWhiteSpace(configuration[EnabledKey]))
        {
            return ForwardedHeadersDecision.Explicit;
        }

        return string.IsNullOrWhiteSpace(configuration[AppServiceSiteNameKey])
            ? ForwardedHeadersDecision.DefaultDisabled
            : ForwardedHeadersDecision.AppServiceDetected;
    }
}

/// <summary>Origen del valor efectivo de <see cref="ForwardedHeadersSettings.Enabled"/>.</summary>
public enum ForwardedHeadersDecision
{
    /// <summary><c>ForwardedHeaders:Enabled</c> está definido: se usa tal cual.</summary>
    Explicit,

    /// <summary>Sin valor explícito y con <c>WEBSITE_SITE_NAME</c>: se activa (Azure App Service).</summary>
    AppServiceDetected,

    /// <summary>Sin valor explícito ni App Service: desactivado.</summary>
    DefaultDisabled
}

internal sealed class ForwardedHeadersSettingsValidator : IValidateOptions<ForwardedHeadersSettings>
{
    public ValidateOptionsResult Validate(string? name, ForwardedHeadersSettings options) =>
        options.ForwardLimit is < 1 or > 5
            ? ValidateOptionsResult.Fail("'ForwardedHeaders:ForwardLimit' debe estar entre 1 y 5.")
            : ValidateOptionsResult.Success;
}
