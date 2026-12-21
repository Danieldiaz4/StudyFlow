using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace StudyFlow.Api.Tests;

public sealed class MeTests : ApiTestBase
{
    [Fact]
    public async Task Me_WithoutToken_Returns401Unauthorized()
    {
        var response = await SendAsync(HttpMethod.Get, MePath);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.True(
            response.Headers.TryGetValues("WWW-Authenticate", out var challenges)
            && challenges.Any(c => c.StartsWith("Bearer", StringComparison.Ordinal)),
            "Falta el desafío WWW-Authenticate: Bearer.");
    }

    [Theory]
    [InlineData(14 * 60, true)]
    [InlineData((15 * 60) + 31, false)]
    public async Task Me_AccessTokenAge_ValidOnlyUntilExpiryPlusClockSkew(int seconds, bool valid)
    {
        var registered = await RegisterAsync();
        Clock.Advance(TimeSpan.FromSeconds(seconds));

        var response = await SendAsync(HttpMethod.Get, MePath, registered.AccessToken);

        if (valid)
        {
            await ReadSuccessAsync<MeDto>(response, HttpStatusCode.OK);
        }
        else
        {
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task Me_TokenSignedWithAnotherKey_Returns401Unauthorized()
    {
        var registered = await RegisterAsync();
        var forged = SignWithOtherKey(registered.AccountId, await SecurityStampDigestAsync(registered.AccountId));

        var response = await SendAsync(HttpMethod.Get, MePath, forged);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Me_PutTrimsDisplayName_AndPersistsIt()
    {
        var registered = await RegisterAsync();

        var put = await SendAsync(HttpMethod.Put, MePath, registered.AccessToken, new { displayName = "  Nueva Ana  " });

        var updated = await ReadSuccessAsync<MeDto>(put, HttpStatusCode.OK);
        Assert.Equal("Nueva Ana", updated.DisplayName);
        Assert.Equal(registered.AccountId, updated.AccountId);

        var get = await ReadSuccessAsync<MeDto>(
            await SendAsync(HttpMethod.Get, MePath, registered.AccessToken), HttpStatusCode.OK);
        Assert.Equal("Nueva Ana", get.DisplayName);
    }

    /// <summary>Token correcto salvo la clave de firma (incluye el claim <c>sst</c> vigente).</summary>
    private string SignWithOtherKey(Guid accountId, string securityStampDigest)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("otra-clave-distinta-de-pruebas-con-mas-de-32-bytes"));
        var now = Clock.GetUtcNow().UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "studyflow-api",
            Audience = "studyflow-app",
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, accountId.ToString()),
                new Claim("sst", securityStampDigest)
            ]),
            NotBefore = now,
            IssuedAt = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
