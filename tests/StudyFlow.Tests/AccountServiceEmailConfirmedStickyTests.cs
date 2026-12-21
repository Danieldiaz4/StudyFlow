using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// La confirmación del correo no se deshace: respuestas de la misma cuenta con <c>emailConfirmed=false</c> (renovación,
/// perfil, acceso) conservan el true de la sesión. Y al cambiar la contraseña con un código, el trabajo previo al cierre
/// no llama a la API con los tokens revocados.
/// </summary>
public sealed class AccountServiceEmailConfirmedStickyTests
{
    private const string AnaEmail = "ana@studyflow.test";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly RecordingSignOutHook _hook = new();
    private readonly AccountService _service;

    public AccountServiceEmailConfirmedStickyTests()
    {
        var api = new Conexion(new HttpClient(_handler), new FakeConnectivity(), NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance, () => _hook);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountSession Session(bool emailConfirmed, DateTimeOffset? expiresAtUtc = null) =>
        new(Ana, AnaEmail, "Ana", "access-old", expiresAtUtc ?? Now.AddMinutes(15), "refresh-old", emailConfirmed);

    [Fact]
    public async Task Refresh_SentBeforeConfirmation_KeepsEmailConfirmed()
    {
        _store.Session = Session(emailConfirmed: true, expiresAtUtc: Now.AddSeconds(30));
        _handler.Route("auth/refresh").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accessToken: "access-new", refreshToken: "refresh-new", emailConfirmed: false));

        var token = await _service.GetAccessTokenAsync(Ct);

        Assert.True(token.IsSuccess);
        Assert.Equal("access-new", _store.Session!.AccessToken);
        Assert.True(_store.Session.EmailConfirmed);
        Assert.True((await _service.GetCurrentAsync(Ct))!.EmailConfirmed);
    }

    [Fact]
    public void KeepEmailConfirmation_OtherAccount_DoesNotCopy()
    {
        var other = new AccountSession(FakeApiHandler.BeaId, "bea@studyflow.test", "Bea", "a", Now, "r", false);

        Assert.False(AccountService.KeepEmailConfirmation(other, Session(emailConfirmed: true)).EmailConfirmed);
    }

    [Fact]
    public async Task ResetPassword_SessionOfThatEmail_UsesRevokedHookWithoutCallingApi()
    {
        _store.Session = Session(emailConfirmed: false);
        _handler.Route("auth/password-reset/confirm").Reply(HttpStatusCode.NoContent);

        var result = await _service.ResetPasswordAsync(AnaEmail, "123456", "Clave-Nueva-2026", Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { Ana }, _hook.Revoked);
        Assert.Empty(_hook.SignedOut);
        Assert.Single(_handler.Calls);
        Assert.Null(_store.Session);
    }

    private sealed class RecordingSignOutHook : IAccountSignOutHook
    {
        public List<Guid> SignedOut { get; } = [];
        public List<Guid> Revoked { get; } = [];

        public Task BeforeSignOutAsync(Guid accountId, CancellationToken cancellationToken)
        {
            SignedOut.Add(accountId);
            return Task.CompletedTask;
        }

        public Task OnSessionRevokedAsync(Guid accountId, CancellationToken cancellationToken)
        {
            Revoked.Add(accountId);
            return Task.CompletedTask;
        }
    }
}
