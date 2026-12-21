using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Invitación por código: creación, consulta, revocación, caducidad y conservación del código en memoria.</summary>
public sealed class FriendsServiceInvitationTests : IDisposable
{
    private const string Code = "ABCD2345";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceInvitationTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void ReplyCreate(string code = Code, DateTimeOffset? expires = null) =>
        _handler.Route("invitations").Reply(HttpStatusCode.OK,
            FriendsTestData.Invitation(code, expires ?? FriendsTestData.Expires));

    [Fact]
    public async Task CreateInvitationAsync_Success_ReturnsCodeAndPostsWithBearer()
    {
        ReplyCreate();

        var result = await _service.CreateInvitationAsync(Ct);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsActive);
        Assert.Equal(Code, result.Value.Code);
        Assert.Equal(FriendsTestData.Expires, result.Value.ExpiresAtUtc);
        var call = Assert.Single(_handler.CallsTo("invitations"));
        Assert.Equal("Bearer " + FakeAuthenticatedApiCaller.AccessToken, call.Authorization);
    }

    [Fact]
    public async Task GetInvitationAsync_DifferentExpiry_ForgetsCodeButStaysActive()
    {
        ReplyCreate();
        await _service.CreateInvitationAsync(Ct);
        _handler.Route("invitations/current").Reply(HttpStatusCode.OK,
            FriendsTestData.InvitationStatus(true, FriendsTestData.Expires.AddHours(1)));

        var result = await _service.GetInvitationAsync(Ct);

        Assert.True(result.Value!.IsActive);
        Assert.Null(result.Value.Code);
        Assert.False(result.Value.HasCode);
    }

    [Fact]
    public async Task RevokeInvitationAsync_Success_DeletesCurrentAndBecomesInactive()
    {
        ReplyCreate();
        await _service.CreateInvitationAsync(Ct);
        _handler.Route("invitations/current").Reply(HttpStatusCode.NoContent);
        _handler.Route("invitations/current").Reply(HttpStatusCode.OK,
            FriendsTestData.InvitationStatus(true, FriendsTestData.Expires));

        var revoked = await _service.RevokeInvitationAsync(Ct);
        var after = await _service.GetInvitationAsync(Ct);

        Assert.True(revoked.IsSuccess);
        Assert.Equal(HttpMethod.Delete, Assert.Single(_handler.CallsTo("invitations/current"), c => c.Method == HttpMethod.Delete).Method);
        Assert.Null(after.Value!.Code);
    }

    [Fact]
    public async Task GetInvitationAsync_CreatedWhileGetInFlight_KeepsCreatedCode()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Route("invitations/current").Hold(started, release, HttpStatusCode.OK,
            FriendsTestData.InvitationStatus(false, null));
        var get = _service.GetInvitationAsync(Ct);
        await started.Task.WaitAsync(SafetyNet.Limit, Ct);
        ReplyCreate();
        await _service.CreateInvitationAsync(Ct);

        release.TrySetResult();
        var result = await get;

        Assert.Equal(Code, result.Value!.Code);
    }
}
