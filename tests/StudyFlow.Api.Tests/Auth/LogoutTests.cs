using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class LogoutTests : ApiTestBase
{
    [Fact]
    public async Task Logout_OneDevice_RevokesItsTokenButNotTheOtherDevice()
    {
        var email = NewEmail();
        var phone = await RegisterAsync(email, deviceName: "Movil");
        var computer = await LoginAsync(email, deviceName: "PC");

        var logout = await PostAsync(LogoutPath, new { refreshToken = phone.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var phoneRefresh = await RefreshAsync(phone.RefreshToken);
        await AssertProblemAsync(phoneRefresh, HttpStatusCode.Unauthorized, "invalid_refresh_token");

        var computerRefresh = await RefreshSuccessAsync(computer.RefreshToken);
        Assert.Equal(computer.AccountId, computerRefresh.AccountId);
    }

    [Fact]
    public async Task Logout_WithAlreadyRotatedToken_Returns204AndSuccessorStopsWorking()
    {
        var registered = await RegisterAsync();
        var successor = await RefreshSuccessAsync(registered.RefreshToken);

        var logout = await PostAsync(LogoutPath, new { refreshToken = registered.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var successorRefresh = await RefreshAsync(successor.RefreshToken);
        await AssertProblemAsync(successorRefresh, HttpStatusCode.Unauthorized, "invalid_refresh_token");
    }
}
