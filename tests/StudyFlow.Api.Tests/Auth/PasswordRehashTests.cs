using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Rehash de la contraseña sin cambiar el sello (no cierra otros dispositivos) y carrera entre un acceso con la
/// contraseña antigua y un restablecimiento (el acceso se rechaza).
/// </summary>
public sealed class PasswordRehashTests : ApiTestBase
{
    private const string NewPassword = "contrasena-nueva-de-prueba-2";

    [Fact]
    public async Task Login_HashNeedsRehash_RehashesWithoutRevokingOtherDevices()
    {
        var email = NewEmail();
        var phone = await RegisterAsync(email, deviceName: "Teléfono");
        var (stampBefore, _) = await ReadPasswordStateAsync(phone.AccountId);
        await SetLegacyHashAsync(phone.AccountId, Password);

        var laptop = await LoginAsync(email, deviceName: "Portátil");

        var (stampAfter, hashAfter) = await ReadPasswordStateAsync(phone.AccountId);
        Assert.Equal(stampBefore, stampAfter);
        Assert.True(Convert.FromBase64String(hashAfter!)[0] == 0x01, "El hash debía rehacerse al formato actual (v3).");
        // El otro dispositivo conserva su token de acceso y su sesión de refresco.
        await ReadSuccessAsync<MeDto>(await SendAsync(HttpMethod.Get, MePath, phone.AccessToken), HttpStatusCode.OK);
        var renewed = await RefreshSuccessAsync(phone.RefreshToken);
        await ReadSuccessAsync<MeDto>(await SendAsync(HttpMethod.Get, MePath, renewed.AccessToken), HttpStatusCode.OK);
        await ReadSuccessAsync<MeDto>(await SendAsync(HttpMethod.Get, MePath, laptop.AccessToken), HttpStatusCode.OK);
        // Y la contraseña sigue entrando con el hash nuevo.
        await LoginAsync(email);
    }

    [Fact]
    public async Task Login_PasswordResetWhileVerifying_RejectsLoginAndCreatesNoSession()
    {
        var email = NewEmail();
        var account = await RegisterAsync(email);
        var sessionsBefore = (await SessionsOfAsync(account.AccountId)).Count;

        // Entre la verificación de la contraseña antigua y la emisión de la sesión, se restablece la contraseña.
        Factory.PasswordHasherHook.AfterNextVerify(() => SimulateReset(account.AccountId, NewPassword));
        var login = await PostAsync(LoginPath, new { email, password = Password });

        await AssertUnauthorizedAsync(login, "invalid_credentials");
        Assert.Equal(sessionsBefore, (await SessionsOfAsync(account.AccountId)).Count);
        await LoginAsync(email, NewPassword);
    }

    private async Task SetLegacyHashAsync(Guid accountId, string password)
    {
        var legacy = new PasswordHasher<AppUser>(Microsoft.Extensions.Options.Options.Create(
            new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 }));
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hash = legacy.HashPassword(new AppUser(), password);
        await db.Users.Where(u => u.Id == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, hash), TestContext.Current.CancellationToken);
    }

    private async Task<(string? Stamp, string? Hash)> ReadPasswordStateAsync(Guid accountId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var state = await db.Users.AsNoTracking().Where(u => u.Id == accountId)
            .Select(u => new { u.SecurityStamp, u.PasswordHash })
            .SingleAsync(TestContext.Current.CancellationToken);
        return (state.SecurityStamp, state.PasswordHash);
    }

    /// <summary>Lo que confirma un restablecimiento: hash y sello nuevos (síncrono: corre dentro del hasher).</summary>
    private void SimulateReset(Guid accountId, string newPassword)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hash = new PasswordHasher<AppUser>().HashPassword(new AppUser(), newPassword);
        var stamp = Guid.NewGuid().ToString();
        db.Users.Where(u => u.Id == accountId)
            .ExecuteUpdate(s => s.SetProperty(u => u.PasswordHash, hash).SetProperty(u => u.SecurityStamp, stamp));
    }
}
