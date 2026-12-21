namespace StudyFlow.Api.Options;

/// <summary>
/// Límite de peticiones por IP de cliente para <c>/api/v1/auth/*</c>. Hay dos políticas con cubos
/// independientes (opciones con nombre): credenciales (<c>login</c>/<c>register</c>, sección
/// <c>RateLimiting:Auth</c>) y sesión (<c>refresh</c>/<c>logout</c>, sección <c>RateLimiting:Session</c>),
/// para que una ráfaga de intentos de acceso desde una red con NAT no impida renovar ni cerrar sesión.
/// </summary>
public sealed class AuthRateLimitOptions
{
    /// <summary>Política y nombre de opciones de <c>login</c> y <c>register</c>.</summary>
    public const string CredentialsPolicy = "auth-credentials";
    public const string CredentialsSectionName = "RateLimiting:Auth";

    /// <summary>Política y nombre de opciones de <c>refresh</c> y <c>logout</c>.</summary>
    public const string SessionPolicy = "auth-session";
    public const string SessionSectionName = "RateLimiting:Session";

    public bool Enabled { get; set; } = true;
    public int PermitLimit { get; set; } = 20;
    public int WindowSeconds { get; set; } = 60;
}
