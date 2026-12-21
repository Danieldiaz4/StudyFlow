using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Construye JWT a mano (HMAC con la clave de pruebas) para comprobar qué claims rechaza la API.
/// No usa el servicio de tokens del servidor, así que cada variante puede romper un solo criterio.
/// <c>securityStampDigest</c> es el claim <c>sst</c> (resumen del <c>SecurityStamp</c>); <c>null</c> lo omite.
/// </summary>
public static class TestJwt
{
    public static string Create(
        Guid subject,
        DateTimeOffset now,
        string issuer = ApiFactory.Issuer,
        string audience = ApiFactory.Audience,
        string algorithm = "HS256",
        string key = ApiFactory.SigningKey,
        string? securityStampDigest = null)
    {
        var signingInput = BuildSigningInput(algorithm, subject, now, issuer, audience, securityStampDigest);
        var data = Encoding.ASCII.GetBytes(signingInput);
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var signature = algorithm switch
        {
            "HS256" => HMACSHA256.HashData(keyBytes, data),
            "HS512" => HMACSHA512.HashData(keyBytes, data),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Algoritmo no previsto en el helper.")
        };

        return signingInput + "." + Base64Url(signature);
    }

    /// <summary>Token sin firma (<c>alg: none</c>) con los mismos claims.</summary>
    public static string CreateUnsigned(Guid subject, DateTimeOffset now, string? securityStampDigest = null) =>
        BuildSigningInput("none", subject, now, ApiFactory.Issuer, ApiFactory.Audience, securityStampDigest) + ".";

    private static string BuildSigningInput(
        string algorithm, Guid subject, DateTimeOffset now, string issuer, string audience, string? securityStampDigest)
    {
        var header = JsonSerializer.Serialize(new Dictionary<string, string> { ["alg"] = algorithm, ["typ"] = "JWT" });
        var claims = new Dictionary<string, object>
        {
            ["sub"] = subject.ToString(),
            ["iss"] = issuer,
            ["aud"] = audience,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(15).ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N")
        };
        if (securityStampDigest is not null)
        {
            claims["sst"] = securityStampDigest;
        }

        var payload = JsonSerializer.Serialize(claims);

        return Base64Url(Encoding.UTF8.GetBytes(header)) + "." + Base64Url(Encoding.UTF8.GetBytes(payload));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
