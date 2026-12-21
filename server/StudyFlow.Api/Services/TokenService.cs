using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public sealed record AccessToken(string Token, DateTime ExpiresAtUtc);

public interface ITokenService
{
    /// <summary>
    /// Emite un token de acceso con el resumen del <paramref name="securityStamp"/> vigente de la cuenta (claim
    /// <see cref="SecurityStampClaim.Name"/>): cambiar el sello invalida los tokens emitidos antes.
    /// </summary>
    AccessToken CreateAccessToken(Guid accountId, string? securityStamp);

    string GenerateRefreshToken();

    byte[] HashRefreshToken(string refreshToken);
}

/// <summary>Emite JWT HS256 de acceso y genera/resume tokens de refresco opacos.</summary>
public sealed class TokenService : ITokenService
{
    private const int RefreshTokenBytes = 32;

    private static readonly JsonWebTokenHandler Handler = new() { SetDefaultTimesOnTokenCreation = false };

    private readonly JwtOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SigningCredentials _signingCredentials;

    public TokenService(IOptions<JwtOptions> options, TimeProvider timeProvider)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _signingCredentials = new SigningCredentials(CreateSigningKey(_options), SecurityAlgorithms.HmacSha256);
    }

    public static SymmetricSecurityKey CreateSigningKey(JwtOptions options) =>
        new(Encoding.UTF8.GetBytes(options.SigningKey));

    public AccessToken CreateAccessToken(Guid accountId, string? securityStamp)
    {
        // Segundos enteros: coincide exactamente con el claim "exp".
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(_timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var expiresAt = issuedAt.AddMinutes(_options.AccessTokenMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, accountId.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new Claim(SecurityStampClaim.Name, SecurityStampClaim.Compute(securityStamp))
            ]),
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _signingCredentials
        };

        return new AccessToken(Handler.CreateToken(descriptor), expiresAt.UtcDateTime);
    }

    public string GenerateRefreshToken() =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(RefreshTokenBytes));

    public byte[] HashRefreshToken(string refreshToken) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));
}
