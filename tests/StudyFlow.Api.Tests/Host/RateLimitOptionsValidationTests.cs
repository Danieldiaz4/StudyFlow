using Microsoft.Extensions.Options;

namespace StudyFlow.Api.Tests;

/// <summary>Límites inválidos de peticiones: el host no debe arrancar.</summary>
public sealed class RateLimitOptionsValidationTests
{
    [Theory]
    [InlineData("RateLimiting:FriendRequestsByIp:PermitLimit", "0", "RateLimiting:FriendRequestsByIp")]
    public void CreateHost_InvalidRateLimitOption_FailsWithOptionsValidation(string key, string value, string section)
    {
        using var factory = new ApiFactory(settings: new Dictionary<string, string?> { [key] = value });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.True(
            HasInnerException<OptionsValidationException>(exception),
            $"Se esperaba OptionsValidationException. Excepción: {exception}");
        Assert.Contains(section, exception.ToString(), StringComparison.Ordinal);
    }

    private static bool HasInnerException<T>(Exception exception) where T : Exception
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is T)
            {
                return true;
            }
        }

        return false;
    }
}
