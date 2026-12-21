using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Endpoints de publicaciones, vitrina, perfiles, actividad y reacciones de <see cref="Conexion"/>.</summary>
public sealed class ConexionSharingTests
{
    private const string Token = "access-prueba";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid PostId = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000b");
    private static readonly DateTime Occurred = new(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc);
    private readonly FakeApiHandler _handler = new();
    private readonly FakeConnectivity _connectivity = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion Create() => new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);

    private static JsonElement Body(FakeApiHandler.ApiCall call) => JsonDocument.Parse(call.Body).RootElement;

    // ---------- Publicaciones ----------

    [Fact]
    public async Task CreatePostAsync_Achievement_PostsCamelCaseBodyWithBearer()
    {
        _handler.Route("me/posts").Reply(HttpStatusCode.Created, SharingTestData.Post(PostId));
        var request = new CreatePostRequest(PostId, PostKinds.Achievement, "first-session", null, null, Occurred);

        var dto = await Create().CreatePostAsync(Token, request, Ct);

        var call = Assert.Single(_handler.CallsTo("me/posts"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        var json = Body(call);
        Assert.Equal(PostId, json.GetProperty("id").GetGuid());
        Assert.Equal("achievement", json.GetProperty("kind").GetString());
        Assert.Equal("first-session", json.GetProperty("achievementId").GetString());
        Assert.False(json.TryGetProperty("weekStart", out _));
        Assert.EndsWith("Z", json.GetProperty("occurredAtUtc").GetString());
        Assert.Equal(PostId, dto.Id);
    }

    [Fact]
    public async Task CreatePostAsync_WeeklyGoal_SerializesKindWeekStartAndMinutes()
    {
        _handler.Route("me/posts").Reply(HttpStatusCode.OK, SharingTestData.Post(PostId, PostKinds.WeeklyGoal, null, "2026-11-09", 60));
        var request = new CreatePostRequest(PostId, PostKinds.WeeklyGoal, null, "2026-11-09", 60, Occurred);

        await Create().CreatePostAsync(Token, request, Ct);

        var json = Body(Assert.Single(_handler.CallsTo("me/posts")));
        Assert.Equal("weekly_goal", json.GetProperty("kind").GetString());
        Assert.Equal("2026-11-09", json.GetProperty("weekStart").GetString());
        Assert.Equal(60, json.GetProperty("goalMinutes").GetInt32());
        Assert.False(json.TryGetProperty("achievementId", out _));
    }

    // ---------- Actividad y reacciones ----------

    [Fact]
    public async Task GetFeedAsync_CursorAndLimit_EscapesCursorAndSendsLimit()
    {
        _handler.Route("feed").Reply(HttpStatusCode.OK, SharingTestData.FeedPage(null));

        await Create().GetFeedAsync(Token, "a+b/c=", 5, Ct);

        var call = Assert.Single(_handler.CallsTo("feed"));
        Assert.Equal("?before=a%2Bb%2Fc%3D&limit=5", call.Query);
    }

    [Fact]
    public async Task SetReactionAsync_SendsTypeInBodyAndReturnsSummary()
    {
        _handler.Route($"posts/{PostId:D}/reaction").Reply(HttpStatusCode.OK, SharingTestData.Reactions(fire: 1, mine: "fire"));

        var summary = await Create().SetReactionAsync(Token, PostId, new SetReactionRequest("fire"), Ct);

        var call = Assert.Single(_handler.CallsTo($"posts/{PostId:D}/reaction"));
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("fire", Body(call).GetProperty("type").GetString());
        Assert.Equal(1, summary.Fire);
        Assert.Equal("fire", summary.Mine);
    }
}
