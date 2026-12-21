using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class JwtValidationTests : ApiTestBase
{
    [Fact]
    public async Task Me_HandCraftedValidToken_Returns200()
    {
        // Control: el helper genera un token correcto; los demás tests cambian un solo criterio.
        var registered = await RegisterAsync();
        var token = TestJwt.Create(
            registered.AccountId, Clock.GetUtcNow(), securityStampDigest: await SecurityStampDigestAsync(registered.AccountId));

        var response = await SendAsync(HttpMethod.Get, MePath, token);

        await ReadSuccessAsync<MeDto>(response, HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("HS512")]
    [InlineData("none")]
    public async Task Me_TokenWithWrongIssuerOrAlgorithm_Returns401(string tamper)
    {
        var registered = await RegisterAsync();
        var digest = await SecurityStampDigestAsync(registered.AccountId);
        var now = Clock.GetUtcNow();
        var token = tamper switch
        {
            "issuer" => TestJwt.Create(registered.AccountId, now, issuer: "otro-emisor", securityStampDigest: digest),
            "HS512" => TestJwt.Create(registered.AccountId, now, algorithm: "HS512", securityStampDigest: digest),
            _ => TestJwt.CreateUnsigned(registered.AccountId, now, digest)
        };

        var response = await SendAsync(HttpMethod.Get, MePath, token);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("otherAccount")]
    public async Task Me_InvalidSecurityStampDigest_Returns401(string kind)
    {
        var registered = await RegisterAsync();
        string? digest = kind switch
        {
            "missing" => null,
            _ => await SecurityStampDigestAsync((await RegisterAsync()).AccountId)
        };
        var token = TestJwt.Create(registered.AccountId, Clock.GetUtcNow(), securityStampDigest: digest);

        var response = await SendAsync(HttpMethod.Get, MePath, token);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }
}
