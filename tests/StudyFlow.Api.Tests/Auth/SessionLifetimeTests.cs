using System.Net;

namespace StudyFlow.Api.Tests;

/// <summary>Tope de 180 días por familia de sesiones aunque se renueve antes de caducar.</summary>
public sealed class SessionLifetimeTests : ApiTestBase
{
    [Theory]
    [InlineData(14, true)]
    [InlineData(16, false)]
    public async Task Refresh_AfterRenewingEveryFiftyFiveDays_StopsAtDay180(int extraDays, bool valid)
    {
        var token = (await RegisterAsync()).RefreshToken;
        for (var renewal = 0; renewal < 3; renewal++)
        {
            Clock.Advance(TimeSpan.FromDays(55));
            token = (await RefreshSuccessAsync(token)).RefreshToken;
        }

        Clock.Advance(TimeSpan.FromDays(extraDays));
        var response = await RefreshAsync(token);

        if (valid)
        {
            await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.OK);
        }
        else
        {
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_refresh_token");
        }
    }
}
