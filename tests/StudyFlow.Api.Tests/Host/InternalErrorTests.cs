using System.Net;
using System.Text.Json;

namespace StudyFlow.Api.Tests;

public sealed class InternalErrorTests : ApiTestBase
{
    [Fact]
    public async Task Refresh_ForcedServerError_LeavesSessionUsable()
    {
        var registered = await RegisterAsync();
        Factory.TokenFaults.FailRefreshTokenGeneration = true;

        var failed = await RefreshAsync(registered.RefreshToken);
        var problem = await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        AssertNoInternalDetails(problem);

        Factory.TokenFaults.FailRefreshTokenGeneration = false;
        await RefreshSuccessAsync(registered.RefreshToken);
    }

    private static void AssertNoInternalDetails(JsonElement problem)
    {
        var text = problem.GetRawText();
        Assert.DoesNotContain(FaultInjectingTokenService.InternalFailureMessage, text);
        Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
        if (problem.TryGetProperty("detail", out var detail))
        {
            Assert.Equal(JsonValueKind.Null, detail.ValueKind);
        }
    }
}
