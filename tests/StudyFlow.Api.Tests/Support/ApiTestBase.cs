using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de integración. xUnit crea una instancia por test, así que cada test
/// obtiene su propio <see cref="ApiFactory"/> (base de datos y reloj nuevos).
/// </summary>
public abstract class ApiTestBase : IDisposable
{
    protected const string Password = "contrasena-de-prueba-1";
    protected const string RegisterPath = "/api/v1/auth/register";
    protected const string LoginPath = "/api/v1/auth/login";
    protected const string RefreshPath = "/api/v1/auth/refresh";
    protected const string LogoutPath = "/api/v1/auth/logout";
    protected const string MePath = "/api/v1/me";

    protected ApiTestBase()
        : this(new ApiFactory())
    {
    }

    protected ApiTestBase(ApiFactory factory)
    {
        Factory = factory;
        Client = factory.CreateClient();
    }

    protected ApiFactory Factory { get; }

    protected HttpClient Client { get; }

    protected FakeTimeProvider Clock => Factory.Clock;

    public void Dispose()
    {
        Client.Dispose();
        Factory.Dispose();
    }

    protected static string NewEmail() => $"persona.{Guid.NewGuid():N}@example.com";

    protected Task<HttpResponseMessage> PostAsync(string path, object body) =>
        SendAsync(HttpMethod.Post, path, null, body);

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return Client.SendAsync(request);
    }

    protected async Task<AuthResponseDto> RegisterAsync(
        string? email = null, string displayName = "Ana", string? deviceName = null, string password = Password)
    {
        var response = await PostAsync(RegisterPath, new { email = email ?? NewEmail(), password, displayName, deviceName })
            .ConfigureAwait(false);
        return await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.Created).ConfigureAwait(false);
    }

    protected async Task<AuthResponseDto> LoginAsync(string email, string password = Password, string? deviceName = null)
    {
        var response = await PostAsync(LoginPath, new { email, password, deviceName }).ConfigureAwait(false);
        return await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.OK).ConfigureAwait(false);
    }

    protected Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        PostAsync(RefreshPath, new { refreshToken });

    protected async Task<AuthResponseDto> RefreshSuccessAsync(string refreshToken)
    {
        var response = await RefreshAsync(refreshToken).ConfigureAwait(false);
        return await ReadSuccessAsync<AuthResponseDto>(response, HttpStatusCode.OK).ConfigureAwait(false);
    }

    /// <summary>Lee el cuerpo esperado; el mensaje de fallo incluye el cuerpo real como evidencia.</summary>
    protected static async Task<T> ReadSuccessAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.True(
            response.StatusCode == expected,
            $"Se esperaba {(int)expected} y llegó {(int)response.StatusCode}. Cuerpo: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Cuerpo vacío.");
    }

    /// <summary>Comprueba estado, <c>application/problem+json</c> y la extensión <c>code</c>.</summary>
    protected static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
    {
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.True(
            response.StatusCode == expected,
            $"Se esperaba {(int)expected} y llegó {(int)response.StatusCode}. Cuerpo: {body}");
        Assert.True(
            response.Content.Headers.ContentType?.MediaType == "application/problem+json",
            $"Content-Type inesperado: '{response.Content.Headers.ContentType}'. Cuerpo: {body}");

        using var document = JsonDocument.Parse(body);
        var actual = document.RootElement.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        Assert.True(actual == code, $"Se esperaba code '{code}' y llegó '{actual}'. Cuerpo: {body}");
        return document.RootElement.Clone();
    }

    protected Task<HttpResponseMessage> PutMeAsync(string accessToken, object body) =>
        SendAsync(HttpMethod.Put, MePath, accessToken, body);

    /// <summary>Respuesta 401 cuyo <c>code</c> es uno de los indicados.</summary>
    protected static async Task AssertUnauthorizedAsync(HttpResponseMessage response, params string[] allowedCodes)
    {
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.True(
            response.StatusCode == HttpStatusCode.Unauthorized,
            $"Se esperaba 401 y llegó {(int)response.StatusCode}. Cuerpo: {body}");
        using var document = JsonDocument.Parse(body);
        var actual = document.RootElement.TryGetProperty("code", out var codeElement) ? codeElement.GetString() : null;
        Assert.True(
            actual is not null && allowedCodes.Contains(actual),
            $"Se esperaba code en [{string.Join(", ", allowedCodes)}] y llegó '{actual}'. Cuerpo: {body}");
    }

    /// <summary>Sesión de refresco guardada para ese token (la BD solo guarda su hash), o <c>null</c>.</summary>
    protected async Task<RefreshSession?> FindSessionAsync(string refreshToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sessions = await db.RefreshSessions.AsNoTracking().ToListAsync().ConfigureAwait(false);
        return sessions.SingleOrDefault(s => s.TokenHash.AsSpan().SequenceEqual(hash));
    }

    /// <summary>Todas las sesiones de refresco de una cuenta (vigentes, rotadas o revocadas).</summary>
    protected async Task<List<RefreshSession>> SessionsOfAsync(Guid accountId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RefreshSessions.AsNoTracking().Where(s => s.UserId == accountId).ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Claim <c>sst</c> correcto para la cuenta: resumen de su <c>SecurityStamp</c> vigente.</summary>
    protected async Task<string> SecurityStampDigestAsync(Guid accountId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stamp = await db.Users.AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => u.SecurityStamp)
            .SingleAsync()
            .ConfigureAwait(false);
        return Services.SecurityStampClaim.Compute(stamp);
    }

    /// <summary>Número de cuentas con ese email (0 o 1 en condiciones normales).</summary>
    protected async Task<int> CountAccountsWithEmailAsync(string email)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Users.AsNoTracking().CountAsync(u => u.Email == email).ConfigureAwait(false);
    }

    /// <summary>Problema 400 <c>validation_failed</c> con un error para el campo indicado.</summary>
    protected static async Task<JsonElement> AssertValidationErrorAsync(HttpResponseMessage response, string field)
    {
        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed").ConfigureAwait(false);
        Assert.True(
            problem.TryGetProperty("errors", out var errors) && errors.TryGetProperty(field, out _),
            $"Falta el error del campo '{field}'. Problema: {problem}");
        return problem;
    }
}
