using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Login agotado no impide renovar ni cerrar sesión (cubos separados).</summary>
public sealed class AuthBucketIsolationTests : ApiTestBase
{
    public AuthBucketIsolationTests()
        : base(new ApiFactory(authPermitLimit: 3))
    {
    }

    [Fact]
    public async Task LoginExhausted_RefreshAndLogoutAreNotLimited()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await AssertProblemAsync(await PostAsync(LoginPath, new { email = NewEmail(), password = Password }),
                HttpStatusCode.Unauthorized, "invalid_credentials");
        }

        await AssertProblemAsync(await PostAsync(LoginPath, new { email = NewEmail(), password = Password }),
            HttpStatusCode.TooManyRequests, "rate_limited");

        await AssertProblemAsync(await RefreshAsync(Convert.ToBase64String(new byte[32])),
            HttpStatusCode.Unauthorized, "invalid_refresh_token");
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostAsync(LogoutPath, new { refreshToken = Convert.ToBase64String(new byte[32]) })).StatusCode);
    }
}

/// <summary>Sesión agotada (refresh) no impide iniciar sesión; refresh y logout comparten cubo.</summary>
public sealed class SessionBucketIsolationTests : ApiTestBase
{
    public SessionBucketIsolationTests()
        : base(new ApiFactory(sessionPermitLimit: 2))
    {
    }

    [Fact]
    public async Task RefreshExhausted_LoginStillWorksAndLogoutIsLimited()
    {
        var unknown = Convert.ToBase64String(new byte[32]);
        await AssertProblemAsync(await RefreshAsync(unknown), HttpStatusCode.Unauthorized, "invalid_refresh_token");
        await AssertProblemAsync(await RefreshAsync(unknown), HttpStatusCode.Unauthorized, "invalid_refresh_token");

        var limited = await RefreshAsync(unknown);
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"), "Falta la cabecera Retry-After.");

        await AssertProblemAsync(await PostAsync(LogoutPath, new { refreshToken = unknown }),
            HttpStatusCode.TooManyRequests, "rate_limited");

        await AssertProblemAsync(await PostAsync(LoginPath, new { email = NewEmail(), password = Password }),
            HttpStatusCode.Unauthorized, "invalid_credentials");
    }
}
