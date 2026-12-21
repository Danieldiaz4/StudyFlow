using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de publicaciones, vitrina, actividad, reacciones y perfil (etapa 3). Amplía
/// <see cref="SafetyTestBase"/> con las llamadas a esos endpoints y lecturas de la BD.
/// </summary>
public abstract class SharingTestBase : SafetyTestBase
{
    protected const string MyPostsPath = "/api/v1/me/posts";
    protected const string ShowcasePath = "/api/v1/me/showcase";
    protected const string FeedPath = "/api/v1/feed";

    protected SharingTestBase()
    {
    }

    protected SharingTestBase(ApiFactory factory)
        : base(factory)
    {
    }

    // ---------- Fechas ----------

    /// <summary>Ahora según el reloj falso, en UTC (kind Utc: se serializa con sufijo Z).</summary>
    protected DateTime Now => Clock.GetUtcNow().UtcDateTime;

    protected DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>Lunes de la semana que contiene <paramref name="day"/>.</summary>
    protected static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>Lunes de la semana actual según el reloj falso.</summary>
    protected DateOnly CurrentWeek => MondayOf(Today);

    protected static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------- Publicaciones ----------

    protected Task<HttpResponseMessage> PostAchievementAsync(
        string accessToken, Guid id, string achievementId = "first-session", DateTime? occurredAtUtc = null) =>
        SendAsync(HttpMethod.Post, MyPostsPath, accessToken, new
        {
            id,
            kind = "achievement",
            achievementId,
            occurredAtUtc = occurredAtUtc ?? Now
        });

    protected Task<HttpResponseMessage> PostWeeklyGoalAsync(
        string accessToken, Guid id, DateOnly weekStart, int goalMinutes = 120) =>
        SendAsync(HttpMethod.Post, MyPostsPath, accessToken, new
        {
            id,
            kind = "weekly_goal",
            weekStart = Iso(weekStart),
            goalMinutes,
            occurredAtUtc = Now
        });

    /// <summary>Publica un logro nuevo con un Id aleatorio y devuelve la publicación creada.</summary>
    protected async Task<PostDto> PublishAchievementAsync(AuthResponseDto account, string achievementId = "first-session") =>
        await ReadSuccessAsync<PostDto>(
            await PostAchievementAsync(account.AccessToken, Guid.NewGuid(), achievementId), HttpStatusCode.Created);

    /// <summary>Publica la meta semanal de <paramref name="weekStart"/> y devuelve la publicación creada.</summary>
    protected async Task<PostDto> PublishWeeklyGoalAsync(AuthResponseDto account, DateOnly weekStart, int goalMinutes = 120) =>
        await ReadSuccessAsync<PostDto>(
            await PostWeeklyGoalAsync(account.AccessToken, Guid.NewGuid(), weekStart, goalMinutes), HttpStatusCode.Created);

    protected Task<HttpResponseMessage> GetMyPostsAsync(string accessToken, string? query = null) =>
        SendAsync(HttpMethod.Get, MyPostsPath + (query ?? string.Empty), accessToken);

    protected Task<HttpResponseMessage> DeletePostAsync(string accessToken, Guid postId) =>
        SendAsync(HttpMethod.Delete, $"{MyPostsPath}/{postId}", accessToken);

    // ---------- Vitrina ----------

    protected Task<HttpResponseMessage> SetShowcaseAsync(string accessToken, object body) =>
        SendAsync(HttpMethod.Put, ShowcasePath, accessToken, body);

    // ---------- Actividad ----------

    protected Task<HttpResponseMessage> GetFeedResponseAsync(string accessToken, string? query = null) =>
        SendAsync(HttpMethod.Get, FeedPath + (query ?? string.Empty), accessToken);

    protected async Task<FeedDto> GetFeedAsync(string accessToken, string? query = null) =>
        await ReadSuccessAsync<FeedDto>(await GetFeedResponseAsync(accessToken, query), HttpStatusCode.OK);

    // ---------- Reacciones ----------

    protected static string ReactionPath(Guid postId) => $"/api/v1/posts/{postId}/reaction";

    protected Task<HttpResponseMessage> PutReactionAsync(string accessToken, Guid postId, string? type) =>
        SendAsync(HttpMethod.Put, ReactionPath(postId), accessToken, new { type });

    protected Task<HttpResponseMessage> RemoveReactionAsync(string accessToken, Guid postId) =>
        SendAsync(HttpMethod.Delete, ReactionPath(postId), accessToken);

    protected async Task<ReactionSummaryDto> ReactAsync(AuthResponseDto account, Guid postId, string type) =>
        await ReadSuccessAsync<ReactionSummaryDto>(await PutReactionAsync(account.AccessToken, postId, type), HttpStatusCode.OK);

    // ---------- Perfil ----------

    protected static string ProfilePath(Guid accountId) => $"/api/v1/friends/{accountId}/profile";

    protected Task<HttpResponseMessage> GetProfileAsync(string accessToken, Guid accountId) =>
        SendAsync(HttpMethod.Get, ProfilePath(accountId), accessToken);

    // ---------- Privacidad ----------

    protected async Task<PrivacyDto> GetPrivacyDtoAsync(string accessToken) =>
        await ReadSuccessAsync<PrivacyDto>(await GetPrivacyAsync(accessToken), HttpStatusCode.OK);

    // ---------- Lectura de la BD ----------

    protected Task<int> CountPostsOfAsync(Guid accountId) =>
        QueryDbAsync(db => db.SharedPosts.CountAsync(p => p.AuthorId == accountId));

    protected Task<bool> PostExistsAsync(Guid postId) =>
        QueryDbAsync(db => db.SharedPosts.AnyAsync(p => p.Id == postId));

    protected Task<int> CountReactionsOnAsync(Guid postId) =>
        QueryDbAsync(db => db.PostReactions.CountAsync(r => r.PostId == postId));

    /// <summary>Reacciones que la cuenta ha puesto en cualquier publicación.</summary>
    protected Task<int> CountReactionsByAsync(Guid accountId) =>
        QueryDbAsync(db => db.PostReactions.CountAsync(r => r.UserId == accountId));

    /// <summary>Reacciones que la cuenta ha puesto sobre una publicación concreta.</summary>
    protected Task<int> CountReactionsByOnAsync(Guid accountId, Guid postId) =>
        QueryDbAsync(db => db.PostReactions.CountAsync(r => r.UserId == accountId && r.PostId == postId));

    /// <summary>Logros de la vitrina de la cuenta, en orden de posición.</summary>
    protected Task<List<string>> ShowcaseOfAsync(Guid accountId) =>
        QueryDbAsync(db => db.ShowcaseItems
            .AsNoTracking()
            .Where(i => i.UserId == accountId)
            .OrderBy(i => i.Position)
            .Select(i => i.AchievementId)
            .ToListAsync());

    /// <summary>Publicación de la cuenta: cadena de su Id y ningún email en la respuesta.</summary>
    protected static void AssertNoPrivateData(string body, AuthResponseDto account) =>
        AssertNoEmail(body, account.Email);
}

