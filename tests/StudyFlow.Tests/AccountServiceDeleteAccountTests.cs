using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Eliminación de la cuenta en <see cref="AccountService"/>: validación, errores de la API y cierre de sesión local.</summary>
public sealed class AccountServiceDeleteAccountTests
{
    private const string Password = "Clave-Secreta-2026";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAccountSessionStore _store = new();
    private readonly AccountService _service;
    private int _accountChanged;

    public AccountServiceDeleteAccountTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new AccountService(api, _store, _time, NullLogger<AccountService>.Instance);
        _service.AccountChanged += (_, _) => _accountChanged++;
        _store.Session = Session(Ana);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sesión guardada que no necesita renovarse (caduca dentro de 15 minutos).</summary>
    private static AccountSession Session(Guid accountId, DateTimeOffset? expiresAtUtc = null) =>
        new(accountId, "ana@studyflow.test", "Ana", "access-old", expiresAtUtc ?? Now.AddMinutes(15), "refresh-old");

    private IReadOnlyList<FakeApiHandler.ApiCall> DeleteCalls => _handler.CallsTo("me/delete");

    [Fact]
    public async Task DeleteAccountAsync_Success_PostsPasswordClearsSessionAndRaisesAccountChanged()
    {
        _handler.Route("me/delete").Reply(HttpStatusCode.NoContent);

        var result = await _service.DeleteAccountAsync(Password, Ct);

        Assert.Equal(AccountResultStatus.Success, result.Status);
        var call = Assert.Single(DeleteCalls);
        Assert.Equal("Bearer access-old", call.Authorization);
        Assert.Contains($"\"password\":\"{Password}\"", call.Body);
        Assert.Null(_store.Session);
        Assert.Equal(1, _store.ClearCount);
        Assert.Equal(1, _accountChanged);
    }

    [Fact]
    public async Task DeleteAccountAsync_Success_ForgetsLastLinkedAccountWhenItIsTheDeletedOne()
    {
        _store.LastLinked = Ana;
        _handler.Route("me/delete").Reply(HttpStatusCode.NoContent);

        await _service.DeleteAccountAsync(Password, Ct);

        Assert.Null(_store.LastLinked);
    }

    [Fact]
    public async Task DeleteAccountAsync_AnotherAccountSignedInDuringCall_KeepsNewSession()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.LastLinked = null;
        _handler.Route("me/delete").Hold(started, release, HttpStatusCode.NoContent);
        _handler.Route("auth/login").Reply(HttpStatusCode.OK,
            FakeApiHandler.AuthJson(accountId: Bea, email: "bea@studyflow.test", displayName: "Bea",
                accessToken: "access-bea", refreshToken: "refresh-bea"));

        var delete = _service.DeleteAccountAsync(Password, Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);
        // Mientras el servidor todavía borra la cuenta anterior, otra cuenta entra en este dispositivo.
        var login = await _service.LoginAsync("bea@studyflow.test", Password, Ct);
        Assert.Equal(AccountResultStatus.Success, login.Status);
        release.SetResult();
        var result = await delete;

        Assert.Equal(AccountResultStatus.Success, result.Status);
        Assert.Equal(Bea, _store.Session!.AccountId);
        Assert.Equal(0, _store.ClearCount);
        // Solo el acceso de Bea avisa; la eliminación de Ana no vuelve a avisar.
        Assert.Equal(1, _accountChanged);
        Assert.Equal(Bea, _store.LastLinked);
    }

    [Fact]
    public async Task DeleteAccountAsync_InvalidPassword_ReturnsInvalidPasswordAndKeepsSession()
    {
        _handler.Route("me/delete").ReplyProblem(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidPassword);

        var result = await _service.DeleteAccountAsync(Password, Ct);

        Assert.Equal(AccountResultStatus.InvalidPassword, result.Status);
        Assert.NotNull(_store.Session);
        Assert.Equal(0, _store.ClearCount);
        Assert.Equal(0, _accountChanged);
    }
}
