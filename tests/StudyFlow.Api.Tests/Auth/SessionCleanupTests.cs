namespace StudyFlow.Api.Tests;

public sealed class SessionCleanupTests : ApiTestBase
{
    [Fact]
    public async Task Login_AfterRotationsAndExpiry_KeepsOnlyCurrentSessionsOfThatAccount()
    {
        var email = NewEmail();
        var first = await RegisterAsync(email);
        var other = await RegisterAsync();
        await RefreshSuccessAsync(first.RefreshToken);

        // Todas las sesiones de ambas cuentas caducan a los 60 días.
        Clock.Advance(TimeSpan.FromDays(61));
        var login = await LoginAsync(email);

        var sessionsOfFirst = await SessionsOfAsync(first.AccountId);
        Assert.Single(sessionsOfFirst);
        Assert.NotNull(await FindSessionAsync(login.RefreshToken));

        // La limpieza es por cuenta: la sesión caducada de la otra cuenta no se toca.
        Assert.Single(await SessionsOfAsync(other.AccountId));
    }
}
