using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Recuperación de la contraseña y confirmación del correo en <see cref="Conexion"/>: rutas, cuerpos y errores.</summary>
public sealed class ConexionEmailCodesTests
{
    private const string NewPassword = "Clave-Nueva-2026";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private readonly FakeApiHandler _handler = new();
    private readonly FakeConnectivity _connectivity = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion Create() => new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);

    private static PasswordResetConfirmRequest ResetConfirm() => new("ana@studyflow.test", "123456", NewPassword);

    [Fact]
    public async Task RequestPasswordResetAsync_Accepted_PostsEmailWithoutAuthorization()
    {
        _handler.Reply(HttpStatusCode.Accepted);

        await Create().RequestPasswordResetAsync(new PasswordResetRequest("ana@studyflow.test"), Ct);

        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/auth/password-reset", call.Path);
        Assert.Equal("{\"email\":\"ana@studyflow.test\"}", call.Body);
        Assert.Null(call.Authorization);
    }

    [Fact]
    public async Task ConfirmPasswordResetAsync_NoContent_PostsEmailCodeAndNewPassword()
    {
        _handler.Reply(HttpStatusCode.NoContent);

        await Create().ConfirmPasswordResetAsync(ResetConfirm(), Ct);

        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/auth/password-reset/confirm", call.Path);
        Assert.Equal($"{{\"email\":\"ana@studyflow.test\",\"code\":\"123456\",\"newPassword\":\"{NewPassword}\"}}", call.Body);
        Assert.Null(call.Authorization);
    }

    [Fact]
    public async Task ConfirmEmailAsync_Success_PostsCodeAndReadsEmailConfirmed()
    {
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.ProfileJson(emailConfirmed: true));

        var profile = await Create().ConfirmEmailAsync("access-1", "123456", Ct);

        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/me/email-confirmation/confirm", call.Path);
        Assert.Equal("Bearer access-1", call.Authorization);
        Assert.Equal("{\"code\":\"123456\"}", call.Body);
        Assert.True(profile.EmailConfirmed);
    }

    [Fact]
    public void ToString_RequestsWithSecrets_DoNotShowValues()
    {
        var texts = new[]
        {
            new PasswordResetRequest("ana@studyflow.test").ToString(),
            ResetConfirm().ToString(),
            new ConfirmEmailRequest("123456").ToString()
        };

        foreach (var text in texts)
        {
            Assert.DoesNotContain("ana@studyflow.test", text);
            Assert.DoesNotContain("123456", text);
            Assert.DoesNotContain(NewPassword, text);
        }
    }
}
