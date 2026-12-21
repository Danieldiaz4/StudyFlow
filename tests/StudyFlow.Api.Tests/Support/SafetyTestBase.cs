using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de privacidad, bloqueos, reportes y eliminación de cuenta (tramo C). Amplía
/// <see cref="SocialTestBase"/> con las llamadas a esos endpoints, siembra directa de bloqueos y lecturas de la BD.
/// </summary>
public abstract class SafetyTestBase : SocialTestBase
{
    protected const string PrivacyPath = "/api/v1/me/privacy";
    protected const string DeleteAccountPath = "/api/v1/me/delete";
    protected const string BlocksPath = "/api/v1/blocks";
    protected const string ReportsPath = "/api/v1/reports";

    protected SafetyTestBase()
        : base(new ApiFactory(settings: Limits(
            ("RateLimiting:Reports:PermitLimit", "10000"),
            ("RateLimiting:AccountDeletion:PermitLimit", "10000"))))
    {
    }

    protected SafetyTestBase(ApiFactory factory)
        : base(factory)
    {
    }

    // ---------- Privacidad ----------

    protected Task<HttpResponseMessage> GetPrivacyAsync(string accessToken) =>
        SendAsync(HttpMethod.Get, PrivacyPath, accessToken);

    protected Task<HttpResponseMessage> SetPrivacyAsync(string accessToken, object body) =>
        SendAsync(HttpMethod.Put, PrivacyPath, accessToken, body);

    // ---------- Bloqueos ----------

    protected Task<HttpResponseMessage> PutBlockAsync(string accessToken, Guid accountId) =>
        SendAsync(HttpMethod.Put, $"{BlocksPath}/{accountId}", accessToken);

    protected Task<HttpResponseMessage> UnblockAsync(string accessToken, Guid accountId) =>
        SendAsync(HttpMethod.Delete, $"{BlocksPath}/{accountId}", accessToken);

    protected async Task<BlocksDto> GetBlocksAsync(string accessToken) =>
        await ReadSuccessAsync<BlocksDto>(
            await SendAsync(HttpMethod.Get, BlocksPath, accessToken), HttpStatusCode.OK);

    // ---------- Reportes y eliminación ----------

    protected Task<HttpResponseMessage> ReportAsync(string accessToken, object body) =>
        SendAsync(HttpMethod.Post, ReportsPath, accessToken, body);

    protected Task<HttpResponseMessage> DeleteAccountAsync(string accessToken, string? password) =>
        SendAsync(HttpMethod.Post, DeleteAccountPath, accessToken, new { password });

    // ---------- Siembra directa en la BD ----------

    /// <summary>Bloqueo de <paramref name="blockerId"/> sobre <paramref name="blockedId"/>, sin borrar relaciones.</summary>
    protected async Task SeedBlockAsync(Guid blockerId, Guid blockedId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Blocks.Add(new Block
        {
            BlockerId = blockerId,
            BlockedId = blockedId,
            CreatedAtUtc = Clock.GetUtcNow().UtcDateTime
        });
        await db.SaveChangesAsync();
    }

    // ---------- Lectura de la BD ----------

    /// <summary>Bloqueos entre las dos cuentas en cualquier sentido.</summary>
    protected Task<int> CountBlocksBetweenAsync(Guid first, Guid second) =>
        QueryDbAsync(db => db.Blocks.CountAsync(
            b => (b.BlockerId == first && b.BlockedId == second) || (b.BlockerId == second && b.BlockedId == first)));

    /// <summary>Bloqueos (hechos o recibidos) de una cuenta.</summary>
    protected Task<int> CountBlocksOfAsync(Guid accountId) =>
        QueryDbAsync(db => db.Blocks.CountAsync(b => b.BlockerId == accountId || b.BlockedId == accountId));

    /// <summary>Bloqueo dirigido de <paramref name="blockerId"/> sobre <paramref name="blockedId"/>.</summary>
    protected Task<int> CountBlocksDirectedAsync(Guid blockerId, Guid blockedId) =>
        QueryDbAsync(db => db.Blocks.CountAsync(b => b.BlockerId == blockerId && b.BlockedId == blockedId));

    protected Task<bool> AccountExistsAsync(Guid accountId) =>
        QueryDbAsync(db => db.Users.AnyAsync(u => u.Id == accountId));

    protected Task<List<Report>> ReportsAsync() =>
        QueryDbAsync(db => db.Reports.AsNoTracking().ToListAsync());
}
