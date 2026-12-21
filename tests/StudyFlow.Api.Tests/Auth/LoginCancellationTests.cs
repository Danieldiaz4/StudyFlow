using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Un acceso fallido cuenta aunque la petición del cliente se cancele.</summary>
public sealed class LoginCancellationTests : ApiTestBase
{
    private const string WrongPassword = "contrasena-incorrecta-1";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoginAsync_WrongPasswordWithCancelledToken_StillCountsFailure(bool cancelBeforeCall)
    {
        var email = NewEmail();
        await RegisterAsync(email);
        using var cts = new CancellationTokenSource();
        if (cancelBeforeCall)
        {
            cts.Cancel();
        }

        var pending = LoginWithScopeAsync(email, cts.Token);
        cts.Cancel();
        var (result, canceled) = await pending;

        AssertFailureOrCancellation(result, canceled);
        Assert.Equal(1, await FailedAccessCountAsync(email));
    }

    private static void AssertFailureOrCancellation(AuthResult? result, bool canceled)
    {
        // Ambos desenlaces son aceptables; lo que se verifica es el contador de la cuenta.
        if (canceled)
        {
            return;
        }

        Assert.NotNull(result);
        Assert.Equal(AuthFailure.InvalidCredentials, result.Failure);
    }

    private async Task<(AuthResult? Result, bool Canceled)> LoginWithScopeAsync(string email, CancellationToken token)
    {
        using var scope = Factory.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        try
        {
            return (await auth.LoginAsync(email, WrongPassword, null, token), false);
        }
        catch (OperationCanceledException)
        {
            return (null, true);
        }
    }

    private async Task<int> FailedAccessCountAsync(string email)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Users
            .AsNoTracking()
            .Where(u => u.Email == email)
            .Select(u => u.AccessFailedCount)
            .SingleAsync();
    }
}
