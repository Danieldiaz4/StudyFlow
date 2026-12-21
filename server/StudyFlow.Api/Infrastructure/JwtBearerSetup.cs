using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Infrastructure;

/// <summary>
/// Configura la validación JWT a partir de <see cref="JwtOptions"/> y del <see cref="TimeProvider"/>
/// inyectado (los tests pueden sustituir ambos).
/// </summary>
internal sealed class JwtBearerSetup(IOptions<JwtOptions> jwtOptions, TimeProvider timeProvider)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (!string.Equals(name, JwtBearerDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return;
        }

        var jwt = jwtOptions.Value;
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = TokenService.CreateSigningKey(jwt),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = ClockSkew,
            LifetimeValidator = ValidateLifetime,
            NameClaimType = JwtRegisteredClaimNames.Sub
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = RejectInvalidAccountAsync,
            OnChallenge = WriteChallengeAsync
        };
    }

    /// <summary>
    /// Un token de acceso aún vigente de una cuenta borrada, sin <c>sub</c> válido o emitido con otro
    /// <c>SecurityStamp</c> (claim <see cref="SecurityStampClaim.Name"/> ausente o distinto: contraseña restablecida, o
    /// sello cambiado a mano por el operador al bloquear una cuenta reportada según <c>docs/procedimiento-reportes.md</c>)
    /// deja de autenticar: todos los endpoints protegidos responden 401 <c>unauthorized</c> sin
    /// gastar cupo de los límites por cuenta. Cuesta una lectura por clave primaria por petición autenticada. No mira
    /// el bloqueo por intentos: una cuenta bloqueada temporalmente conserva su sesión (el 401 haría que la app la cerrara).
    /// </summary>
    private static async Task RejectInvalidAccountAsync(TokenValidatedContext context)
    {
        if (context.Principal is null || !Guid.TryParse(context.Principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, out var accountId))
        {
            context.Fail("El token no identifica una cuenta.");
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var account = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => new { u.SecurityStamp })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted)
            .ConfigureAwait(false);
        if (account is null)
        {
            context.Fail("La cuenta del token ya no existe.");
            return;
        }

        if (!SecurityStampClaim.Matches(context.Principal.FindFirst(SecurityStampClaim.Name)?.Value, account.SecurityStamp))
        {
            context.Fail("El token se emitió con un sello de seguridad que ya no está vigente.");
        }
    }

    public void Configure(JwtBearerOptions options) => Configure(Microsoft.Extensions.Options.Options.DefaultName, options);

    private bool ValidateLifetime(
        DateTime? notBefore, DateTime? expires, SecurityToken token, TokenValidationParameters parameters)
    {
        if (expires is null)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var skew = parameters.ClockSkew;
        return (notBefore is null || notBefore.Value.ToUniversalTime() <= now.Add(skew))
            && expires.Value.ToUniversalTime() > now.Subtract(skew);
    }

    // 401 en formato ProblemDetails en lugar de la respuesta vacía por defecto.
    private static async Task WriteChallengeAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        var response = context.Response;
        response.StatusCode = StatusCodes.Status401Unauthorized;
        response.Headers.WWWAuthenticate = context.AuthenticateFailure is null
            ? "Bearer"
            : "Bearer error=\"invalid_token\"";

        var problems = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails =
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Se requiere autenticación.",
                Extensions = { ["code"] = ErrorCodes.Unauthorized }
            }
        }).ConfigureAwait(false);
    }
}
