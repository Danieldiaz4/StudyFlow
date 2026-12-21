using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Topes por cuenta y finalidad en una ventana de 1 h contada desde el primer envío: 5 envíos y 10 intentos fallidos
/// acumulados. Se prueban con la recuperación de la contraseña (la confirmación comparte la lógica).
/// </summary>
public sealed class EmailCodeLimitsTests : EmailCodesTestBase
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ConfirmReset_TenFailuresInWindow_EveryCodeIsInvalidUntilWindowEnds()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        await RequestResetAsync(email);
        await FailAsync(email, LastResetCode(email), times: 4);
        Clock.Advance(Cooldown);
        await RequestResetAsync(email);
        await FailAsync(email, LastResetCode(email), times: 4);
        Clock.Advance(Cooldown);
        await RequestResetAsync(email);
        await FailAsync(email, LastResetCode(email), times: 2);
        var third = LastResetCode(email);

        // El tercer código solo lleva 2 fallos propios, pero la ventana ya acumula 10.
        await AssertProblemAsync(await ConfirmResetAsync(email, third), HttpStatusCode.BadRequest, "invalid_code");
        Assert.Equal(10, (await ResetRowAsync(account.AccountId)).WindowFailedAttempts);

        // Con los fallos agotados tampoco se envían códigos nuevos dentro de la ventana.
        Clock.Advance(Cooldown);
        Assert.Equal(HttpStatusCode.Accepted, (await RequestResetAsync(email)).StatusCode);
        Assert.Equal(3, CountEmails(email, ResetSubject));
        await LoginAsync(email);
    }

    [Fact]
    public async Task RequestReset_SixthSendInWindow_Returns202WithoutSending()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await RequestResetAsync(email)).StatusCode);
            Clock.Advance(Cooldown);
        }

        var fifth = LastResetCode(email);
        var sixth = await RequestResetAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, sixth.StatusCode);
        Assert.Equal(5, CountEmails(email, ResetSubject));
        Assert.Equal(5, (await ResetRowAsync(account.AccountId)).WindowSendCount);
        // El último código enviado sigue valiendo: el sexto no lo sustituyó.
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmResetAsync(email, fifth)).StatusCode);
    }

    private async Task FailAsync(string email, string code, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await AssertProblemAsync(await ConfirmResetAsync(email, OtherCode(code)), HttpStatusCode.BadRequest, "invalid_code");
        }
    }

    private async Task<EmailCode> ResetRowAsync(Guid accountId) =>
        Assert.Single(await CodesOfAsync(accountId), c => c.Purpose == EmailCodePurpose.PasswordReset);
}
