using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Correspondencia entre los fallos de la API y el <see cref="FriendsResultStatus"/> que ve el ViewModel.</summary>
public sealed class FriendsServiceErrorMappingTests : IDisposable
{
    private const string ValidCode = "ABCDEFGH";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Ana = FakeApiHandler.AnaId;
    private readonly FakeTimeProvider _time = new(FriendsTestData.Now);
    private readonly FakeConnectivity _connectivity = new();
    private readonly FakeApiHandler _handler = new();
    private readonly FakeAuthenticatedApiCaller _caller = new(Ana);
    private readonly FriendsService _service;

    public FriendsServiceErrorMappingTests()
    {
        var api = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);
        _service = new FriendsService(api, _caller, _time, NullLogger<FriendsService>.Instance);
    }

    public void Dispose() => _service.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ApiErrorCodes.InvitationInvalid, FriendsResultStatus.InvitationInvalid)]
    [InlineData(HttpStatusCode.Conflict, ApiErrorCodes.OwnInvitation, FriendsResultStatus.OwnInvitation)]
    [InlineData(HttpStatusCode.Conflict, ApiErrorCodes.AlreadyFriends, FriendsResultStatus.AlreadyFriends)]
    [InlineData(HttpStatusCode.Conflict, ApiErrorCodes.RequestLimitReached, FriendsResultStatus.RequestLimitReached)]
    public async Task SendFriendRequestAsync_KnownServerCode_MapsToStatus(HttpStatusCode status, string code,
        FriendsResultStatus expected)
    {
        _handler.Route("friend-requests").ReplyProblem(status, code);

        var result = await _service.SendFriendRequestAsync(ValidCode, Ct);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task SendFriendRequestAsync_TooManyRequests_MapsWithRetryAfter()
    {
        _handler.Route("friend-requests").ReplyProblem(HttpStatusCode.TooManyRequests, null,
            retryAfter: TimeSpan.FromSeconds(120));

        var result = await _service.SendFriendRequestAsync(ValidCode, Ct);

        Assert.Equal(FriendsResultStatus.TooManyRequests, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(120), result.RetryAfter);
    }
}
