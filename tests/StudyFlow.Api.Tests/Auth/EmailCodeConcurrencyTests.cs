using System.Net;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Peticiones simultáneas sobre los códigos de correo y el restablecimiento (SQLite en memoria, como el resto de tests
/// de concurrencia). Nunca un 500, nunca más intentos de los permitidos y nunca una sesión que sobreviva al cambio.
/// </summary>
public sealed class EmailCodeConcurrencyTests : EmailCodesTestBase
{
    private const int Parallelism = 10;

    [Fact]
    public async Task ConfirmReset_TenWrongCodesInParallel_CodeIsCheckedAtMostFiveTimes()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        await RequestResetAsync(email);
        var code = LastResetCode(email);
        var wrong = OtherCode(code);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, Parallelism).Select(_ => ConfirmResetAsync(email, wrong)));

        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        foreach (var response in responses)
        {
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_code");
        }

        // Cada comprobación reserva antes su intento: solo 5 llegaron a comparar el código.
        var row = Assert.Single(await CodesOfAsync(account.AccountId), c => c.Purpose == EmailCodePurpose.PasswordReset);
        Assert.Equal(5, row.FailedAttempts);
        Assert.Equal(5, row.WindowFailedAttempts);
        await AssertProblemAsync(await ConfirmResetAsync(email, code), HttpStatusCode.BadRequest, "invalid_code");
    }

    [Fact]
    public async Task RequestReset_SimultaneousRequests_QueueOneEmail()
    {
        var email = NewEmail();
        await RegisterAsync(email);

        // Sin fila previa: compiten por crearla.
        var first = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => RequestResetAsync(email)));
        Assert.All(first, r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        Assert.Equal(1, CountEmails(email, ResetSubject));

        // Con fila y la espera cumplida: compiten por sustituir el código.
        Clock.Advance(TimeSpan.FromSeconds(60));
        var second = await Task.WhenAll(Enumerable.Range(0, Parallelism).Select(_ => RequestResetAsync(email)));
        Assert.All(second, r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        Assert.Equal(2, CountEmails(email, ResetSubject));

        // El código que vale es el del último correo encolado.
        Assert.Equal(HttpStatusCode.NoContent, (await ConfirmResetAsync(email, LastResetCode(email))).StatusCode);
    }

    [Fact]
    public async Task ConfirmReset_SimultaneousWithRefresh_NoSessionSurvives()
    {
        for (var round = 0; round < 5; round++)
        {
            var email = NewEmail();
            var account = await RegisterAsync(email);
            await RequestResetAsync(email);
            var code = LastResetCode(email);

            var confirm = ConfirmResetAsync(email, code);
            var refresh = RefreshAsync(account.RefreshToken);
            await Task.WhenAll(confirm, refresh);

            Assert.Equal(HttpStatusCode.NoContent, (await confirm).StatusCode);
            var refreshed = await refresh;
            Assert.True(
                refreshed.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized,
                $"Renovación: {(int)refreshed.StatusCode}.");
            if (refreshed.StatusCode == HttpStatusCode.OK)
            {
                // Ganó la renovación: lo que emitió lleva el sello anterior y deja de valer.
                var rotated = await ReadSuccessAsync<AuthResponseDto>(refreshed, HttpStatusCode.OK);
                await AssertUnauthorizedAsync(await RefreshAsync(rotated.RefreshToken), "invalid_refresh_token");
                await AssertUnauthorizedAsync(await SendAsync(HttpMethod.Get, MePath, rotated.AccessToken), "unauthorized");
            }

            await AssertUnauthorizedAsync(await RefreshAsync(account.RefreshToken), "invalid_refresh_token");
            await AssertUnauthorizedAsync(await SendAsync(HttpMethod.Get, MePath, account.AccessToken), "unauthorized");
            await LoginAsync(email, NewPassword);
        }
    }
}
