using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class RefreshTests : ApiTestBase
{
    [Fact]
    public async Task Refresh_ValidToken_Returns200WithRotatedRefreshToken()
    {
        var registered = await RegisterAsync();

        var rotated = await RefreshSuccessAsync(registered.RefreshToken);

        Assert.NotEqual(registered.RefreshToken, rotated.RefreshToken);
        Assert.Equal(registered.AccountId, rotated.AccountId);
        Assert.False(string.IsNullOrWhiteSpace(rotated.AccessToken));
    }

    [Fact]
    public async Task Refresh_ReusedRotatedToken_RevokesSuccessorToo()
    {
        var registered = await RegisterAsync();
        var successor = await RefreshSuccessAsync(registered.RefreshToken);

        var reuse = await RefreshAsync(registered.RefreshToken);
        await AssertProblemAsync(reuse, HttpStatusCode.Unauthorized, "invalid_refresh_token");

        var successorAfterReuse = await RefreshAsync(successor.RefreshToken);
        await AssertProblemAsync(successorAfterReuse, HttpStatusCode.Unauthorized, "invalid_refresh_token");
    }

    [Theory]
    [InlineData(59, true)]
    [InlineData(61, false)]
    public async Task Refresh_TokenAge_ValidOnlyWithinSixtyDays(int days, bool valid)
    {
        var registered = await RegisterAsync();
        Clock.Advance(TimeSpan.FromDays(days));

        var response = await RefreshAsync(registered.RefreshToken);

        if (valid)
        {
            await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.OK);
        }
        else
        {
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_refresh_token");
        }
    }

    [Fact]
    public async Task Refresh_ConcurrentRequestsWithSameToken_ExactlyOneSucceeds()
    {
        var registered = await RegisterAsync();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 2).Select(_ => RefreshAsync(registered.RefreshToken)));

        var successes = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var rejected = responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized);
        Assert.True(
            successes == 1 && rejected == 1,
            $"Se esperaba exactamente un 200 y un 401; llegó {successes} x 200 y {rejected} x 401 " +
            $"({string.Join(", ", responses.Select(r => (int)r.StatusCode))}).");
    }
}
