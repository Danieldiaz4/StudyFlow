using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Bloqueos, reportes y privacidad en <see cref="FriendsService"/>: validación local, mapeo de errores, caché (bloquear
/// quita la relación, la lista se reordena, un fallo devuelve la última copia) y aislamiento entre cuentas.
/// </summary>
public sealed class FriendsServiceBlockingTests : IDisposable
{
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private static readonly Guid Carla = FakeApiHandler.CarlaId;
    private static readonly DateTimeOffset Nov1 = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Nov10 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Nov13 = FriendsTestData.Now;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceBlockingTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string BlockedItemJson(Guid id, string name, DateTimeOffset at) =>
        JsonSerializer.Serialize(new { accountId = id, displayName = name, blockedAtUtc = at });

    private static string BlockedListJson(params (Guid Id, string Name, DateTimeOffset At)[] items) =>
        JsonSerializer.Serialize(new { blocked = items.Select(i => new { accountId = i.Id, displayName = i.Name, blockedAtUtc = i.At }) });

    private static string PrivacyJson(bool accepts) => JsonSerializer.Serialize(new { acceptsFriendRequests = accepts });

    /// <summary>Carga el resumen en caché.</summary>
    private async Task LoadSummaryAsync(string friends, string requests)
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, friends);
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK, requests);
        var loaded = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.True(loaded.IsSuccess);
    }

    /// <summary>Resumen de la caché: sin red, para comprobar lo que quedó después de un cambio.</summary>
    private async Task<FriendsSummary> CachedSummaryAsync()
    {
        var before = _handler.Calls.Count;
        var result = await _service.GetSummaryAsync(cancellationToken: Ct);
        Assert.Equal(before, _handler.Calls.Count);
        return result.Value!;
    }

    /// <summary>Carga una caché de bloqueados: la lista del servidor es lo que devuelve la primera consulta.</summary>
    private async Task LoadBlockedAsync(string json)
    {
        _handler.Route("blocks").Reply(HttpStatusCode.OK, json);
        var loaded = await _service.GetBlockedAsync(Ct);
        Assert.True(loaded.IsSuccess);
    }

    /// <summary>Le pide la lista al servidor, que falla: el resultado es la última copia en memoria.</summary>
    private async Task<FriendsResult<IReadOnlyList<BlockedAccountItem>>> BlockedFromCacheAsync()
    {
        _handler.Route("blocks").ReplyProblem(HttpStatusCode.InternalServerError, null);
        return await _service.GetBlockedAsync(Ct);
    }

    // ---------- Lista de bloqueados ----------

    [Fact]
    public async Task GetBlockedAsync_Success_SortsMostRecentFirstThenByAccountId()
    {
        _handler.Route("blocks").Reply(HttpStatusCode.OK, BlockedListJson(
            (Carla, "Carla", Nov1), (Carla, "Carla", Nov1), (Bea, "Bea", Nov1), (Ana, "Ana", Nov10)));

        var result = await _service.GetBlockedAsync(Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { Ana, Bea, Carla, Carla }, result.Value!.Select(b => b.AccountId).ToArray());
    }

    [Fact]
    public async Task GetBlockedAsync_AccountChangedDuringQuery_ReturnsAccountChangedAndNeverCachesIt()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Route("blocks").Hold(started, release, HttpStatusCode.OK, BlockedListJson((Bea, "Bea", Nov10)));

        var query = _service.GetBlockedAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);
        _caller.SwitchAccount(Carla);
        release.SetResult();
        var result = await query;

        Assert.Equal(FriendsResultStatus.AccountChanged, result.Status);
        Assert.Null(result.Value);
        // La cuenta nueva no hereda la lista de la anterior.
        var fresh = await BlockedFromCacheAsync();
        Assert.Null(fresh.Value);
    }

    // ---------- Bloquear ----------

    [Fact]
    public async Task BlockAsync_Success_RemovesFriendAndAllRequestsOfThatAccountFromCache()
    {
        await LoadSummaryAsync(
            FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea"), FriendsTestData.Friend(Carla, "Carla")),
            FriendsTestData.Requests(
                incoming: [FriendsTestData.Request(FriendsTestData.RequestFromBea, Bea, "Bea", Nov10)],
                outgoing: [
                    FriendsTestData.Request(FriendsTestData.RequestToBea, Bea, "Bea", Nov10),
                    FriendsTestData.Request(FriendsTestData.RequestToCarla, Carla, "Carla", Nov10)
                ]));
        _handler.Route($"blocks/{Bea:D}").Reply(HttpStatusCode.OK, BlockedItemJson(Bea, "Bea", Nov13));

        var result = await _service.BlockAsync(Bea, Ct);

        Assert.True(result.IsSuccess);
        var summary = await CachedSummaryAsync();
        Assert.Equal(new[] { Carla }, summary.Friends.Select(f => f.AccountId).ToArray());
        Assert.Empty(summary.Incoming);
        Assert.Equal(new[] { FriendsTestData.RequestToCarla }, summary.Outgoing.Select(r => r.Id).ToArray());
    }

    [Fact]
    public async Task BlockAsync_AccountNotFound_RemovesRelationshipsFromCacheAndFails()
    {
        await LoadSummaryAsync(
            FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")),
            FriendsTestData.Requests(
                incoming: [FriendsTestData.Request(FriendsTestData.RequestFromBea, Bea, "Bea", Nov10)],
                outgoing: []));
        _handler.Route($"blocks/{Bea:D}").ReplyProblem(HttpStatusCode.NotFound, ApiErrorCodes.AccountNotFound);

        var result = await _service.BlockAsync(Bea, Ct);

        Assert.Equal(FriendsResultStatus.AccountNotFound, result.Status);
        var summary = await CachedSummaryAsync();
        Assert.Empty(summary.Friends);
        Assert.Empty(summary.Incoming);
    }

    // ---------- Reportar ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t ")]
    public async Task ReportAsync_OtherWithoutComment_ReturnsCommentValidationWithoutCallingServer(string? comment)
    {
        var result = await _service.ReportAsync(Bea, ReportReason.Other, comment, Ct);

        Assert.Equal(FriendsResultStatus.ValidationFailed, result.Status);
        Assert.True(result.FieldErrors.ContainsKey(FriendFields.Comment));
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task ReportAsync_Success_KeepsTheFriendshipInCache()
    {
        await LoadSummaryAsync(FriendsTestData.Friends(FriendsTestData.Friend(Bea, "Bea")), FriendsTestData.Requests([], []));
        _handler.Route("reports").Reply(HttpStatusCode.NoContent);

        var result = await _service.ReportAsync(Bea, ReportReason.Spam, null, Ct);

        Assert.True(result.IsSuccess);
        Assert.Single((await CachedSummaryAsync()).Friends);
    }

    // ---------- Privacidad ----------

    [Fact]
    public async Task SetAcceptsFriendRequestsAsync_Success_SendsFlagAndUpdatesCache()
    {
        _handler.Route("me/privacy").Reply(HttpStatusCode.OK, PrivacyJson(false));

        var result = await _service.SetAcceptsFriendRequestsAsync(false, Ct);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.AcceptsFriendRequests);
        var call = Assert.Single(_handler.CallsTo("me/privacy"));
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Contains("\"acceptsFriendRequests\":false", call.Body);
        _handler.Route("me/privacy").ReplyProblem(HttpStatusCode.InternalServerError, null);
        Assert.False((await _service.GetPrivacyAsync(Ct)).Value!.AcceptsFriendRequests);
    }

    [Fact]
    public async Task GetPrivacyAsync_ChangedDuringQuery_KeepsTheConfirmedChange()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // La consulta (GET) se retiene; la escritura (PUT) del mismo endpoint responde enseguida.
        _handler.Route("me/privacy").Hold(started, release, HttpStatusCode.OK, PrivacyJson(true));
        _handler.Route("me/privacy").Reply(HttpStatusCode.OK, PrivacyJson(false));

        var query = _service.GetPrivacyAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);
        Assert.False((await _service.SetAcceptsFriendRequestsAsync(false, Ct)).Value!.AcceptsFriendRequests);
        release.SetResult();
        var result = await query;

        Assert.False(result.Value!.AcceptsFriendRequests);
    }

    [Fact]
    public async Task Privacy_AccountSwitched_DoesNotShowPreviousAccountSetting()
    {
        _handler.Route("me/privacy").Reply(HttpStatusCode.OK, PrivacyJson(false));
        Assert.False((await _service.GetPrivacyAsync(Ct)).Value!.AcceptsFriendRequests);

        _caller.SwitchAccount(Carla);
        _handler.Route("me/privacy").ReplyProblem(HttpStatusCode.InternalServerError, null);
        var result = await _service.GetPrivacyAsync(Ct);

        Assert.Null(result.Value);
    }

    [Fact]
    public async Task AccountSwitched_ClearsBlockedCacheOfThePreviousAccount()
    {
        await LoadBlockedAsync(BlockedListJson((Bea, "Bea", Nov10)));

        _caller.SwitchAccount(Carla);

        Assert.Null((await BlockedFromCacheAsync()).Value);
    }
}
