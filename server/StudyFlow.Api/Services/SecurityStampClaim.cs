using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace StudyFlow.Api.Services;

/// <summary>
/// Claim privado <c>sst</c> del token de acceso: resumen corto del <c>SecurityStamp</c> de la cuenta al emitirlo
/// (SHA-256 truncado a 16 bytes, en base64url), sin exponer el sello. Cambiar el sello invalida al momento los tokens
/// de acceso ya emitidos. Lo cambia la API al restablecer la contraseña; la API no suspende cuentas, pero el
/// procedimiento manual del operador para bloquear una cuenta reportada (<c>docs/procedimiento-reportes.md</c>) también
/// lo cambia con SQL.
/// </summary>
public static class SecurityStampClaim
{
    public const string Name = "sst";

    private const int DigestBytes = 16;

    /// <summary>Resumen del sello; un sello ausente se trata como vacío (en la emisión y en la validación).</summary>
    public static string Compute(string? securityStamp)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp ?? string.Empty));
        return Base64UrlEncoder.Encode(hash, 0, DigestBytes);
    }

    /// <summary>Comparación en tiempo constante del claim con el sello vigente.</summary>
    public static bool Matches(string? claimValue, string? currentSecurityStamp)
    {
        if (string.IsNullOrEmpty(claimValue))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(claimValue), Encoding.ASCII.GetBytes(Compute(currentSecurityStamp)));
    }
}
