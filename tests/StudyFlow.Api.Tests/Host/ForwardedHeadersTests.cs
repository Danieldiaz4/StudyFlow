using System.Net;
using System.Net.Http.Json;

namespace StudyFlow.Api.Tests;

/// <summary>Con <c>ForwardedHeaders:Enabled</c> desactivado (por defecto) la cabecera se ignora.</summary>
public sealed class ForwardedHeadersDisabledTests : ApiTestBase
{
    public ForwardedHeadersDisabledTests()
        : base(new ApiFactory(authPermitLimit: 2))
    {
    }

    [Fact]
    public async Task Login_ForwardedHeaderIgnored_SharesOneBucket()
    {
        await AssertProblemAsync(await LoginFromAsync("203.0.113.1"), HttpStatusCode.Unauthorized, "invalid_credentials");
        await AssertProblemAsync(await LoginFromAsync("203.0.113.2"), HttpStatusCode.Unauthorized, "invalid_credentials");

        await AssertProblemAsync(await LoginFromAsync("203.0.113.3"), HttpStatusCode.TooManyRequests, "rate_limited");
    }

    private async Task<HttpResponseMessage> LoginFromAsync(string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, LoginPath)
        {
            Content = JsonContent.Create(new { email = NewEmail(), password = Password })
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await Client.SendAsync(request);
    }
}
