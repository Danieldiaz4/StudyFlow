using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de invitaciones y amistades: llamadas de alto nivel a la API y lectura directa de la BD.
/// Por defecto los límites de peticiones son altos; los tests de límite configuran los suyos.
/// </summary>
public abstract class SocialTestBase : ApiTestBase
{
    protected const string InvitationsPath = "/api/v1/invitations";
    protected const string CurrentInvitationPath = "/api/v1/invitations/current";
    protected const string FriendRequestsPath = "/api/v1/friend-requests";
    protected const string FriendsPath = "/api/v1/friends";

    protected static readonly IReadOnlyDictionary<string, string?> HighRateLimits =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["RateLimiting:Invitations:PermitLimit"] = "10000",
            ["RateLimiting:FriendRequests:PermitLimit"] = "10000",
            ["RateLimiting:FriendRequestsByIp:PermitLimit"] = "10000",
            ["RateLimiting:Social:PermitLimit"] = "10000"
        };

    protected SocialTestBase()
        : base(new ApiFactory(settings: HighRateLimits))
    {
    }

    /// <summary>Límites altos más los indicados (que tienen prioridad).</summary>
    protected static Dictionary<string, string?> Limits(params (string Key, string Value)[] overrides)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in HighRateLimits)
        {
            settings[key] = value;
        }

        foreach (var (key, value) in overrides)
        {
            settings[key] = value;
        }

        return settings;
    }

    protected SocialTestBase(ApiFactory factory)
        : base(factory)
    {
    }

    // ---------- Invitaciones ----------

    protected async Task<InvitationDto> CreateInvitationAsync(string accessToken) =>
        await ReadSuccessAsync<InvitationDto>(
            await SendAsync(HttpMethod.Post, InvitationsPath, accessToken), HttpStatusCode.OK);

    protected async Task<string> CreateCodeAsync(string accessToken) =>
        (await CreateInvitationAsync(accessToken)).Code;

    protected async Task<InvitationStatusDto> GetCurrentInvitationAsync(string accessToken) =>
        await ReadSuccessAsync<InvitationStatusDto>(
            await SendAsync(HttpMethod.Get, CurrentInvitationPath, accessToken), HttpStatusCode.OK);

    // ---------- Solicitudes ----------

    protected Task<HttpResponseMessage> RedeemAsync(string accessToken, string? code) =>
        SendAsync(HttpMethod.Post, FriendRequestsPath, accessToken, new { code });

    protected async Task<FriendRequestItemDto> RedeemSuccessAsync(string accessToken, string code) =>
        await ReadSuccessAsync<FriendRequestItemDto>(
            await RedeemAsync(accessToken, code), HttpStatusCode.Created);

    protected async Task<FriendRequestsDto> GetRequestsAsync(string accessToken) =>
        await ReadSuccessAsync<FriendRequestsDto>(
            await SendAsync(HttpMethod.Get, FriendRequestsPath, accessToken), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> AcceptAsync(string accessToken, Guid requestId) =>
        SendAsync(HttpMethod.Post, $"{FriendRequestsPath}/{requestId}/accept", accessToken);

    protected Task<HttpResponseMessage> RejectAsync(string accessToken, Guid requestId) =>
        SendAsync(HttpMethod.Post, $"{FriendRequestsPath}/{requestId}/reject", accessToken);

    protected Task<HttpResponseMessage> CancelAsync(string accessToken, Guid requestId) =>
        SendAsync(HttpMethod.Delete, $"{FriendRequestsPath}/{requestId}", accessToken);

    /// <summary>
    /// <paramref name="from"/> pide amistad a <paramref name="to"/>: <paramref name="to"/> genera un código y
    /// <paramref name="from"/> lo canjea. Devuelve el id de la solicitud.
    /// </summary>
    protected async Task<Guid> SendRequestAsync(AuthResponseDto from, AuthResponseDto to)
    {
        var code = await CreateCodeAsync(to.AccessToken);
        var item = await RedeemSuccessAsync(from.AccessToken, code);
        return item.Id;
    }

    /// <summary>Solicitud de <paramref name="requester"/> aceptada por <paramref name="accepter"/>.</summary>
    protected async Task BecomeFriendsAsync(AuthResponseDto requester, AuthResponseDto accepter)
    {
        var requestId = await SendRequestAsync(requester, accepter);
        await ReadSuccessAsync<FriendItemDto>(
            await AcceptAsync(accepter.AccessToken, requestId), HttpStatusCode.OK);
    }

    // ---------- Amistades ----------

    protected async Task<FriendsDto> GetFriendsAsync(string accessToken) =>
        await ReadSuccessAsync<FriendsDto>(
            await SendAsync(HttpMethod.Get, FriendsPath, accessToken), HttpStatusCode.OK);

    protected Task<HttpResponseMessage> RemoveFriendAsync(string accessToken, Guid accountId) =>
        SendAsync(HttpMethod.Delete, $"{FriendsPath}/{accountId}", accessToken);

    // ---------- Lectura de la BD ----------

    protected async Task<T> QueryDbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        using var scope = Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected Task<Invitation?> FindInvitationAsync(Guid ownerId) =>
        QueryDbAsync(db => db.Invitations.AsNoTracking().SingleOrDefaultAsync(i => i.OwnerId == ownerId));

    protected Task<int> CountInvitationsAsync(Guid ownerId) =>
        QueryDbAsync(db => db.Invitations.CountAsync(i => i.OwnerId == ownerId));

    protected Task<int> CountFriendshipsBetweenAsync(Guid first, Guid second)
    {
        var pair = new AccountPair(first, second);
        return QueryDbAsync(db => db.Friendships.CountAsync(
            f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId));
    }

    protected Task<int> CountFriendRequestsBetweenAsync(Guid first, Guid second)
    {
        var pair = new AccountPair(first, second);
        return QueryDbAsync(db => db.FriendRequests.CountAsync(
            r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId));
    }

    protected Task<int> CountFriendshipsOfAsync(Guid accountId) =>
        QueryDbAsync(db => db.Friendships.CountAsync(f => f.UserLowId == accountId || f.UserHighId == accountId));

    protected Task<int> CountFriendRequestsOfAsync(Guid accountId) =>
        QueryDbAsync(db => db.FriendRequests.CountAsync(r => r.SenderId == accountId || r.RecipientId == accountId));

    // ---------- Siembra directa en la BD ----------

    protected async Task SeedFriendshipAsync(Guid first, Guid second)
    {
        var pair = new AccountPair(first, second);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Friendships.Add(new Friendship
        {
            UserLowId = pair.LowId,
            UserHighId = pair.HighId,
            CreatedAtUtc = Clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync();
    }

    protected async Task SeedRequestAsync(Guid sender, Guid recipient)
    {
        var pair = new AccountPair(sender, recipient);
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.FriendRequests.Add(new FriendRequest
        {
            Id = Guid.CreateVersion7(),
            SenderId = sender,
            RecipientId = recipient,
            UserLowId = pair.LowId,
            UserHighId = pair.HighId,
            CreatedAtUtc = Clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync();
    }

    // ---------- Aserciones ----------

    /// <summary>La respuesta no debe exponer el email de ninguna cuenta.</summary>
    protected static void AssertNoEmail(string body, string email)
    {
        Assert.False(body.Contains(email, StringComparison.OrdinalIgnoreCase), $"El cuerpo expone un email: {body}");
        Assert.False(body.Contains('@'), $"El cuerpo contiene '@': {body}");
    }
}
