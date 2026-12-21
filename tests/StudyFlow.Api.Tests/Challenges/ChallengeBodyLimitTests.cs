using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Límite del cuerpo de <c>PUT /challenges/{id}/contributions/{deviceId}</c> sobre Kestrel real: el
/// <c>TestServer</c> habitual no aplica <c>MaxRequestBodySize</c>, así que solo aquí se comprueba que el tope del
/// endpoint (128 KB) sustituye al general (32 KB).
/// </summary>
public sealed class ChallengeBodyLimitTests : ChallengesTestBase
{
    public ChallengeBodyLimitTests()
        : base(KestrelFactory())
    {
    }

    [Fact]
    public async Task SubmitContributions_FiveHundredSessionsOnKestrel_Returns200WhileOtherBodyLimitsHold()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto);
        var start = challenge.StartUtc.UtcDateTime;
        MoveClockTo(start.AddHours(3));
        ana = await Renew(ana);

        // 500 sesiones de 20 s seguidas (~55 KB de JSON): más que el tope general de 32 KB.
        var sessions = Enumerable.Range(0, 500)
            .Select(i => (Guid.NewGuid(), start.AddSeconds(i * 20), 20))
            .ToArray();

        var counted = await SubmitAsync(ana, challenge.Id, Guid.NewGuid(), sessions);

        Assert.Equal(500 * 20, counted);

        // Controles: el general sigue en 32 KB en otro endpoint y el del envío no pasa de 128 KB.
        var padding = new string('x', 40 * 1024);
        var goal = await SendAsync(
            HttpMethod.Put, $"{ChallengesPath}/{challenge.Id}/goal", ana.AccessToken, new { goalMinutes = 60, padding });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, goal.StatusCode);

        var oversized = await SendAsync(
            HttpMethod.Put,
            $"{ChallengesPath}/{challenge.Id}/contributions/{Guid.NewGuid()}",
            ana.AccessToken,
            new { sessions = Array.Empty<object>(), padding = new string('x', 130 * 1024) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    private static ApiFactory KestrelFactory()
    {
        var factory = new ApiFactory(settings: ChallengeSettings());
        factory.UseKestrel(0);
        return factory;
    }
}
