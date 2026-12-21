using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>Endpoints de privacidad, bloqueos, reportes y eliminación de cuenta de <see cref="Conexion"/> (tramo C).</summary>
public sealed class ConexionPrivacyTests
{
    private const string Token = "access-prueba";
    private const string Password = "Clave-Secreta-2026";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private static readonly Guid Bea = FakeApiHandler.BeaId;
    private readonly FakeApiHandler _handler = new();
    private readonly FakeConnectivity _connectivity = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion Create() => new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, Server);

    private static string BlockedItem(Guid id, string name = "Bea") =>
        $$"""{"accountId":"{{id:D}}","displayName":"{{name}}","blockedAtUtc":"2026-11-10T10:00:00Z"}""";

    // ---------- Privacidad ----------

    [Fact]
    public async Task GetPrivacyAsync_Success_GetsMePrivacyWithBearer()
    {
        _handler.Route("me/privacy").Reply(HttpStatusCode.OK, """{"acceptsFriendRequests":true}""");

        var response = await Create().GetPrivacyAsync(Token, Ct);

        var call = Assert.Single(_handler.CallsTo("me/privacy"));
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.True(response.AcceptsFriendRequests);
    }

    [Fact]
    public async Task UpdatePrivacyAsync_Success_PutsAcceptsFlag()
    {
        _handler.Route("me/privacy").Reply(HttpStatusCode.OK, """{"acceptsFriendRequests":false}""");

        var response = await Create().UpdatePrivacyAsync(Token, new UpdatePrivacyRequest(false), Ct);

        var call = Assert.Single(_handler.CallsTo("me/privacy"));
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Contains("\"acceptsFriendRequests\":false", call.Body);
        Assert.False(response.AcceptsFriendRequests);
    }

    // ---------- Eliminación de cuenta ----------

    [Fact]
    public async Task DeleteAccountAsync_NoContent_PostsPasswordWithBearer()
    {
        _handler.Route("me/delete").Reply(HttpStatusCode.NoContent);

        await Create().DeleteAccountAsync(Token, Password, Ct);

        var call = Assert.Single(_handler.CallsTo("me/delete"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Contains($"\"password\":\"{Password}\"", call.Body);
    }

    // ---------- Bloqueos ----------

    [Fact]
    public async Task BlockAccountAsync_Success_PutsToAccountRoute()
    {
        _handler.Route($"blocks/{Bea:D}").Reply(HttpStatusCode.OK, BlockedItem(Bea));

        var item = await Create().BlockAccountAsync(Token, Bea, Ct);

        var call = Assert.Single(_handler.CallsTo($"blocks/{Bea:D}"));
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Equal(Bea, item.AccountId);
    }

    // ---------- Reportes ----------

    [Fact]
    public async Task ReportAccountAsync_NoComment_PostsReasonWithoutCommentField()
    {
        _handler.Route("reports").Reply(HttpStatusCode.NoContent);

        await Create().ReportAccountAsync(Token, new CreateReportRequest(Bea, "spam", null), Ct);

        var call = Assert.Single(_handler.CallsTo("reports"));
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("Bearer " + Token, call.Authorization);
        Assert.Contains($"\"accountId\":\"{Bea:D}\"", call.Body);
        Assert.Contains("\"reason\":\"spam\"", call.Body);
        Assert.DoesNotContain("comment", call.Body);
    }
}
