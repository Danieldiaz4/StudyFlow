using System.Net;

namespace StudyFlow.Api.Tests;

public sealed class LockoutTests : ApiTestBase
{
    private const string WrongPassword = "contrasena-incorrecta-1";

    [Fact]
    public async Task Login_FifthFailedAttempt_LocksOutEvenWithCorrectPassword()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var failed = await PostAsync(LoginPath, new { email, password = WrongPassword });
            await AssertProblemAsync(failed, HttpStatusCode.Unauthorized, "invalid_credentials");
        }

        var fifth = await PostAsync(LoginPath, new { email, password = WrongPassword });
        await AssertProblemAsync(fifth, HttpStatusCode.Unauthorized, "locked_out");

        var correct = await PostAsync(LoginPath, new { email, password = Password });
        await AssertProblemAsync(correct, HttpStatusCode.Unauthorized, "locked_out");
    }

    [Fact]
    public async Task Login_EightConcurrentFailures_AllReturn401AndCorrectPasswordIsLockedOut()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => PostAsync(LoginPath, new { email, password = WrongPassword })));

        foreach (var response in responses)
        {
            await AssertUnauthorizedAsync(response, "invalid_credentials", "locked_out");
        }

        var correct = await PostAsync(LoginPath, new { email, password = Password });
        await AssertProblemAsync(correct, HttpStatusCode.Unauthorized, "locked_out");
    }

    [Theory]
    [InlineData(240, false)]
    [InlineData(301, true)]
    public async Task Login_CorrectPasswordAfterLockout_SucceedsOnlyAfterFiveMinutes(int seconds, bool unlocked)
    {
        var email = NewEmail();
        await RegisterAsync(email);
        await FailLoginAsync(email, 5);

        Clock.Advance(TimeSpan.FromSeconds(seconds));
        var response = await PostAsync(LoginPath, new { email, password = Password });

        if (unlocked)
        {
            await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.OK);
        }
        else
        {
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "locked_out");
        }
    }

    private async Task FailLoginAsync(string email, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await PostAsync(LoginPath, new { email, password = WrongPassword });
        }
    }
}
