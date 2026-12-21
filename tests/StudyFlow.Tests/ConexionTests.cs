using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class ConexionTests
{
    private const string Secret = "Clave-Secreta-2026";
    private static readonly Uri Server = new("https://api.studyflow.test/");
    private readonly FakeApiHandler _handler = new();
    private readonly FakeConnectivity _connectivity = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Conexion Create(Uri? server = null) =>
        new(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, server ?? Server);

    private static LoginRequest Login() => new("ana@studyflow.test", Secret);

    [Fact]
    public async Task LoginAsync_NoNetwork_ThrowsNoNetworkWithoutCallingHandler()
    {
        _connectivity.NetworkAccess = NetworkAccess.None;

        var error = await Assert.ThrowsAsync<ApiException>(() => Create().LoginAsync(Login(), Ct));

        Assert.Equal(ApiErrorKind.NoNetwork, error.Kind);
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public void Constructor_HttpAddress_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance, new Uri("http://api.studyflow.test/")));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("https://studyflow-api.azurewebsites.net", "https://studyflow-api.azurewebsites.net/")]
    public void FromBuildSetting_Value_ServerAddressIsNormalizedOrNotConfigured(string value, string? expected)
    {
        var conexion = new Conexion(new HttpClient(_handler), _connectivity, NullLogger<Conexion>.Instance,
            Conexion.FromBuildSetting(value));

        Assert.Equal(expected, conexion.ServerAddress?.ToString());
        Assert.Equal(expected is not null, conexion.IsConfigured);
    }

    [Fact]
    public async Task RegisterAsync_Success_PostsCamelCaseBodyToAuthRegister()
    {
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson());

        await Create().RegisterAsync(new RegisterRequest("ana@studyflow.test", Secret, "Ana"), Ct);

        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/auth/register", call.Path);
        Assert.Contains("\"displayName\":\"Ana\"", call.Body);
        Assert.Contains("\"email\":\"ana@studyflow.test\"", call.Body);
        Assert.DoesNotContain("deviceName", call.Body);
        Assert.Null(call.Authorization);
    }

    [Fact]
    public async Task RefreshAsync_Success_PostsRefreshTokenToAuthRefresh()
    {
        _handler.Reply(HttpStatusCode.OK, FakeApiHandler.AuthJson(refreshToken: "refresh-2"));

        await Create().RefreshAsync("refresh-1", Ct);

        var call = Assert.Single(_handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("/api/v1/auth/refresh", call.Path);
        Assert.Equal("{\"refreshToken\":\"refresh-1\"}", call.Body);
    }

    [Fact]
    public async Task RegisterAsync_BadRequestWithErrors_ThrowsValidationWithFieldErrors()
    {
        _handler.ReplyProblem(HttpStatusCode.BadRequest, ApiErrorCodes.ValidationFailed,
            errors: new Dictionary<string, string[]> { ["Email"] = ["El correo no es válido."] });

        var error = await Assert.ThrowsAsync<ApiException>(() =>
            Create().RegisterAsync(new RegisterRequest("mal", Secret, "Ana"), Ct));

        Assert.Equal(ApiErrorKind.Validation, error.Kind);
        Assert.Equal(["El correo no es válido."], error.FieldErrors["Email"]);
    }

    [Theory]
    [InlineData(ApiErrorKind.Unauthorized, 401, ApiErrorCodes.Unauthorized, true)]
    [InlineData(ApiErrorKind.Unauthorized, 401, ApiErrorCodes.InvalidRefreshToken, false)]
    [InlineData(ApiErrorKind.Unauthorized, 401, "UNAUTHORIZED", false)]
    [InlineData(ApiErrorKind.Forbidden, 403, ApiErrorCodes.Unauthorized, false)]
    public void IsRejectedWith_OnlyUnauthorizedWithExactCode(ApiErrorKind kind, int status, string? code, bool expected)
    {
        var error = new ApiException(kind, "La API respondió.", status, code);

        Assert.Equal(expected, error.IsRejectedWith(ApiErrorCodes.Unauthorized));
    }

    [Fact]
    public async Task LoginAsync_TooManyRequests_ThrowsWithRetryAfter()
    {
        _handler.ReplyProblem(HttpStatusCode.TooManyRequests, null, retryAfter: TimeSpan.FromSeconds(30));

        var error = await Assert.ThrowsAsync<ApiException>(() => Create().LoginAsync(Login(), Ct));

        Assert.Equal(ApiErrorKind.TooManyRequests, error.Kind);
        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
    }

    [Fact]
    public async Task LoginAsync_CallerCancels_ThrowsOperationCanceledNotApiException()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.HoldUntilCancelled(started);
        using var cts = new CancellationTokenSource();

        var call = Create().LoginAsync(Login(), cts.Token);
        await started.Task.WaitAsync(SafetyNet.Limit);
        cts.Cancel();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(SafetyNet.Limit));
        Assert.IsNotType<ApiException>(error);
    }

    [Fact]
    public void ToString_DtosWithSecrets_DoNotExposePasswordOrTokens()
    {
        var texts = new[]
        {
            new RegisterRequest("ana@studyflow.test", Secret, "Ana").ToString(),
            new LoginRequest("ana@studyflow.test", Secret).ToString(),
            new RefreshTokenRequest("refresh-secreto").ToString(),
            new AuthResponse(FakeApiHandler.AnaId, "ana@studyflow.test", "Ana", "access-secreto", DateTimeOffset.UtcNow, "refresh-secreto").ToString(),
            new AccountSession(FakeApiHandler.AnaId, "ana@studyflow.test", "Ana", "access-secreto", DateTimeOffset.UtcNow, "refresh-secreto").ToString(),
            new AccessTokenResult(AccountResultStatus.Success, "access-secreto").ToString()
        };

        foreach (var text in texts)
        {
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain("secreto", text);
        }
    }
}
