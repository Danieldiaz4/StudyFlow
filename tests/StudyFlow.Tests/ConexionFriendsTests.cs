using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Endpoints de invitaciones y amistades de <see cref="Conexion"/>: verbo, ruta, cabecera, cuerpo y contrato.</summary>
public sealed class ConexionFriendsTests
{
    private const string Token = "access-prueba";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid RequestId = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid FriendId = FakeApiHandler.BeaId;
    private static readonly DateTimeOffset Expires = new(2026, 11, 13, 11, 0, 0, TimeSpan.Zero);
    private readonly FakeApiHandler _handler = new();
    private readonly FakeConnectivity _connectivity = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion Create() => new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);

    // ---------- Verbos, rutas y cabeceras ----------

    [Fact]
    public async Task CreateInvitationAsync_Success_PostsToInvitationsWithBearer()
    {
        _handler.Route("invitations").Reply(HttpStatusCode.OK, FriendsTestData.Invitation("ABCD2345", Expires));

        var response = await Create().CreateInvitationAsync(Token, Ct);

        var call = Assert.Single(_handler.CallsTo("invitations"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Equal("ABCD2345", response.Code);
        Assert.Equal(Expires, response.ExpiresAtUtc);
    }

    [Fact]
    public async Task SendFriendRequestAsync_Success_PostsCodeInCamelCaseBody()
    {
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK,
            FriendsTestData.Request(RequestId, FriendId, "Bea", Expires));

        var item = await Create().SendFriendRequestAsync(Token, "ABCDEFGH", Ct);

        var call = Assert.Single(_handler.CallsTo("friend-requests"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Equal("{\"code\":\"ABCDEFGH\"}", call.Body);
        Assert.Equal(RequestId, item.Id);
        Assert.Equal("Bea", item.DisplayName);
    }

    [Fact]
    public async Task SendFriendRequestAsync_NotFoundWithInvitationInvalid_KeepsCode()
    {
        _handler.Route("friend-requests").ReplyProblem(HttpStatusCode.NotFound, ApiErrorCodes.InvitationInvalid);

        var error = await Assert.ThrowsAsync<ApiException>(() => Create().SendFriendRequestAsync(Token, "ABCDEFGH", Ct));

        Assert.Equal(ApiErrorKind.NotFound, error.Kind);
        Assert.Equal(ApiErrorCodes.InvitationInvalid, error.Code);
        Assert.Equal(404, error.StatusCode);
    }

    [Fact]
    public async Task AcceptFriendRequestAsync_Success_PostsToAcceptRoute()
    {
        _handler.Route($"friend-requests/{RequestId:D}/accept").Reply(HttpStatusCode.OK,
            FriendsTestData.Friend(FriendId, "Bea"));

        var friend = await Create().AcceptFriendRequestAsync(Token, RequestId, Ct);

        var call = Assert.Single(_handler.CallsTo($"friend-requests/{RequestId:D}/accept"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Equal(FriendId, friend.AccountId);
    }

    [Fact]
    public async Task GetFriendsAsync_Success_GetsFriendsWithBearer()
    {
        _handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends(FriendsTestData.Friend(FriendId, "Bea")));

        var response = await Create().GetFriendsAsync(Token, Ct);

        var call = Assert.Single(_handler.CallsTo("friends"));
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Single(response.Friends);
    }

    // ---------- Respuestas fuera de contrato ----------

    [Fact]
    public async Task GetFriendRequestsAsync_RequestWithoutCreatedAt_ThrowsInvalidResponse()
    {
        _handler.Route("friend-requests").Reply(HttpStatusCode.OK,
            "{\"incoming\":[{\"id\":\"" + RequestId + "\",\"accountId\":\"" + FriendId + "\",\"displayName\":\"Bea\"}],\"outgoing\":[]}");

        var error = await Assert.ThrowsAsync<ApiException>(() => Create().GetFriendRequestsAsync(Token, Ct));

        Assert.Equal(ApiErrorKind.InvalidResponse, error.Kind);
    }
}
