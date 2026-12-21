using System.Net;
using System.Net.Http.Json;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Tests;

/// <summary>Envío de login con una cabecera <c>X-Forwarded-For</c> concreta.</summary>
internal static class ForwardedLogin
{
    public static Task<HttpResponseMessage> SendAsync(HttpClient client, string path, string password, string email, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { email, password })
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request);
    }
}

/// <summary>
/// <c>FORWARDEDHEADERS_ENABLED=TRUE</c> junto a <c>ForwardedHeaders:Enabled=true</c>: el arranque funciona y una
/// cabecera con varias entradas se cuenta por la última (la que añade el proxy), sin poder eludir el límite.
/// </summary>
public sealed class BuiltInForwardedHeadersTrueTests : ApiTestBase
{
    public BuiltInForwardedHeadersTrueTests()
        : base(new ApiFactory(
            authPermitLimit: 2,
            settings: new Dictionary<string, string?>
            {
                ["FORWARDEDHEADERS_ENABLED"] = "TRUE",
                [ForwardedHeadersSettings.EnabledKey] = "true"
            }))
    {
    }

    [Fact]
    public async Task Login_ForwardedListWithTwoEntries_CountsOneCoherentClient()
    {
        // Dos entradas: la primera la controla el cliente; el bucket que cuenta es el de la última.
        await AssertProblemAsync(await Send("198.51.100.7, 203.0.113.1"), HttpStatusCode.Unauthorized, "invalid_credentials");
        await AssertProblemAsync(await Send("198.51.100.7, 203.0.113.1"), HttpStatusCode.Unauthorized, "invalid_credentials");

        // Mismo cliente real (última entrada) => agotado aunque cambie la primera entrada.
        await AssertProblemAsync(await Send("1.1.1.1, 203.0.113.1"), HttpStatusCode.TooManyRequests, "rate_limited");
        await AssertProblemAsync(await Send("203.0.113.1"), HttpStatusCode.TooManyRequests, "rate_limited");

        // La primera entrada no consumió un cubo propio: 198.51.100.7 sigue libre.
        await AssertProblemAsync(await Send("198.51.100.7"), HttpStatusCode.Unauthorized, "invalid_credentials");
    }

    private Task<HttpResponseMessage> Send(string forwardedFor) =>
        ForwardedLogin.SendAsync(Client, LoginPath, Password, NewEmail(), forwardedFor);
}
