using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Recuperación de la contraseña y confirmación del correo en <see cref="AccountService"/>: validación local, errores de
/// la API, cierre de la sesión local al cambiar la contraseña y reflejo de <see cref="AccountSession.EmailConfirmed"/>.
/// </summary>
public sealed class AccountServiceRecoveryTests
{
    private const string NewPassword = "Clave-Nueva-2026";
    private const string AnaEmail = "ana@studyflow.test";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly AccountService _service;
    private readonly List<AccountChangeReason?> _changes = [];

    public AccountServiceRecoveryTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance);
        _service.AccountChanged += (_, e) => _changes.Add((e as AccountChangedEventArgs)?.Reason);
        _store.Session = Session();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sesión guardada de Ana que no necesita renovarse (caduca dentro de 15 minutos).</summary>
    private static AccountSession Session(DateTimeOffset? expiresAtUtc = null, bool emailConfirmed = false) =>
        new(Ana, AnaEmail, "Ana", "access-old", expiresAtUtc ?? Now.AddMinutes(15), "refresh-old", emailConfirmed);

    // ---------- RequestPasswordResetAsync ----------

    [Fact]
    public async Task RequestPasswordResetAsync_Accepted_PostsTrimmedEmailAndKeepsSession()
    {
        _handler.Route("auth/password-reset").Reply(HttpStatusCode.Accepted);

        var result = await _service.RequestPasswordResetAsync("  ana@studyflow.test ", Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Null(result.Account);
        var call = Assert.Single(_handler.CallsTo("auth/password-reset"));
        Assert.Equal("{\"email\":\"ana@studyflow.test\"}", call.Body);
        Assert.Null(call.Authorization);
        Assert.NotNull(_store.Session);
        Assert.Empty(_changes);
    }

    // ---------- ResetPasswordAsync ----------

    [Fact]
    public async Task ResetPasswordAsync_InvalidFields_ReturnsAllFieldErrorsWithoutCallingServer()
    {
        var result = await _service.ResetPasswordAsync("ana", "12a", "corta", Ct);

        Assert.Equal(AccountResultStatus.ValidationFailed, result.Status);
        Assert.Contains(AccountFields.Email, result.FieldErrors.Keys);
        Assert.Equal("El código tiene 6 números.", Assert.Single(result.FieldErrors[AccountFields.Code]));
        Assert.Contains(AccountFields.NewPassword, result.FieldErrors.Keys);
        Assert.DoesNotContain(AccountFields.Password, result.FieldErrors.Keys);
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task ResetPasswordAsync_SameAccountSignedIn_ClearsLocalSessionAndRaisesSessionExpired()
    {
        _handler.Route("auth/password-reset/confirm").Reply(HttpStatusCode.NoContent);

        var result = await _service.ResetPasswordAsync(" ANA@studyflow.test ", "123 456", NewPassword, Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Null(result.Account);
        var call = Assert.Single(_handler.CallsTo("auth/password-reset/confirm"));
        Assert.Equal($"{{\"email\":\"ANA@studyflow.test\",\"code\":\"123456\",\"newPassword\":\"{NewPassword}\"}}", call.Body);
        Assert.Null(call.Authorization);
        Assert.Null(_store.Session);
        Assert.Null(_service.CurrentAccountId);
        Assert.Null(await _service.GetCurrentAsync(Ct));
        Assert.Equal([AccountChangeReason.SessionExpired], _changes);
        // El servidor ya revocó las sesiones: no hace falta revocar la local.
        await _service.WhenBackgroundIdleAsync();
        Assert.Empty(_handler.CallsTo("auth/logout"));
    }

    [Fact]
    public async Task ResetPasswordAsync_OtherAccountSignedIn_KeepsSessionWithoutRaising()
    {
        _handler.Route("auth/password-reset/confirm").Reply(HttpStatusCode.NoContent);

        var result = await _service.ResetPasswordAsync("bea@studyflow.test", "123456", NewPassword, Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Null(result.Account);
        Assert.Equal(Ana, _store.Session!.AccountId);
        Assert.Equal(0, _store.ClearCount);
        Assert.Equal(Ana, _service.CurrentAccountId);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task ResetPasswordAsync_PendingSwitchToSameAccount_DiscardsPendingWithoutRevoking()
    {
        _store.LastLinked = Ana;
        _handler.Route("auth/login").Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(accountId: FakeApiHandler.BeaId,
            email: "bea@studyflow.test", displayName: "Bea", accessToken: "access-bea", refreshToken: "refresh-bea"));
        _handler.Route("auth/password-reset/confirm").Reply(HttpStatusCode.NoContent);
        var login = await _service.LoginAsync("bea@studyflow.test", NewPassword, Ct);
        Assert.Equal(AccountResultStatus.AccountSwitchRequired, login.Status);

        await _service.ResetPasswordAsync("bea@studyflow.test", "123456", NewPassword, Ct);
        var confirm = await _service.ConfirmAccountSwitchAsync(login.PendingSwitch!, Ct);
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.AccountSwitchExpired, confirm.Status);
        Assert.Equal(Ana, _store.Session!.AccountId);
        Assert.Empty(_handler.CallsTo("auth/logout"));
    }

    // ---------- RequestEmailConfirmationAsync ----------

    [Fact]
    public async Task RequestEmailConfirmationAsync_AlreadyConfirmed_ReturnsSuccessAndMarksSessionConfirmed()
    {
        _handler.Route("me/email-confirmation").ReplyProblem(HttpStatusCode.Conflict, ApiErrorCodes.EmailAlreadyConfirmed);

        var result = await _service.RequestEmailConfirmationAsync(Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.True(result.Account!.EmailConfirmed);
        Assert.True(_store.Session!.EmailConfirmed);
        Assert.Equal("refresh-old", _store.Session.RefreshToken);
        Assert.True((await _service.GetCurrentAsync(Ct))!.EmailConfirmed);
        Assert.Empty(_changes);
    }

    // ---------- ConfirmEmailAsync ----------

    [Fact]
    public async Task ConfirmEmailAsync_Success_PostsNormalizedCodeAndSavesConfirmedSession()
    {
        _handler.Route("me/email-confirmation/confirm").Reply(HttpStatusCode.OK,
            FakeApiHandler.ProfileJson(displayName: "Ana Nueva", emailConfirmed: true));

        var result = await _service.ConfirmEmailAsync(" 123 456 ", Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal(new AccountInfo(Ana, AnaEmail, "Ana Nueva", true), result.Account);
        var call = Assert.Single(_handler.CallsTo("me/email-confirmation/confirm"));
        Assert.Equal("{\"code\":\"123456\"}", call.Body);
        Assert.Equal("Bearer access-old", call.Authorization);
        Assert.True(_store.Session!.EmailConfirmed);
        Assert.Equal("Ana Nueva", _store.Session.DisplayName);
        Assert.Equal("access-old", _store.Session.AccessToken);
        Assert.Equal("refresh-old", _store.Session.RefreshToken);
        Assert.True((await _service.GetCurrentAsync(Ct))!.EmailConfirmed);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task ConfirmEmailAsync_SignedOutWhileRequestInFlight_ReturnsNotSignedInWithoutResurrectingSession()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Route("me/email-confirmation/confirm").Hold(started, release, HttpStatusCode.OK,
            FakeApiHandler.ProfileJson(emailConfirmed: true));
        _handler.Route("auth/logout").Reply(HttpStatusCode.NoContent);

        var confirm = _service.ConfirmEmailAsync("123456", Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);
        await _service.LogoutAsync();
        release.SetResult();
        var result = await confirm;
        await _service.WhenBackgroundIdleAsync();

        Assert.Equal(AccountResultStatus.NotSignedIn, result.Status);
        Assert.Null(_store.Session);
        Assert.Null(await _service.GetCurrentAsync(Ct));
    }

    // ---------- EmailConfirmed en el resto de respuestas ----------
}
