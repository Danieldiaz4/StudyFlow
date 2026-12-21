using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>Conectividad controlable (sustituye a <c>Connectivity.Current</c>).</summary>
public sealed class FakeConnectivity : IConnectivity
{
    public NetworkAccess NetworkAccess { get; set; } = NetworkAccess.Internet;
    public IEnumerable<ConnectionProfile> ConnectionProfiles { get; } = Array.Empty<ConnectionProfile>();
    public event EventHandler<ConnectivityChangedEventArgs> ConnectivityChanged { add { } remove { } }
}

/// <summary>Sustituye a <c>SecureStorage</c>; cada operación puede fallar a voluntad.</summary>
public sealed class FakeSecureStorage : ISecureStorage
{
    private readonly Dictionary<string, string> _values = [];

    public Exception? GetError { get; set; }
    public Exception? SetError { get; set; }
    public Exception? RemoveError { get; set; }
    /// <summary>Número de llamadas a <see cref="Remove"/>, también las que fallan.</summary>
    public int RemoveCalls { get; private set; }

    public bool Contains(string key) => _values.ContainsKey(key);

    public void Put(string key, string value) => _values[key] = value;

    public Task<string?> GetAsync(string key)
    {
        if (GetError is not null) return Task.FromException<string?>(GetError);
        return Task.FromResult(_values.TryGetValue(key, out var value) ? value : null);
    }

    public Task SetAsync(string key, string value)
    {
        if (SetError is not null) return Task.FromException(SetError);
        _values[key] = value;
        return Task.CompletedTask;
    }

    public bool Remove(string key)
    {
        RemoveCalls++;
        if (RemoveError is not null) throw RemoveError;
        return _values.Remove(key);
    }

    public void RemoveAll() => _values.Clear();
}

/// <summary>
/// Handler HTTP falso. Hay dos colas de respuestas:
/// <list type="bullet">
/// <item><description>Por ruta (<see cref="Route"/>): si una ruta tiene cola, sus peticiones consumen solo esa cola, en su
/// orden, sin importar cuándo llegan las demás. Si la cola de la ruta se agota, la petición falla.</description></item>
/// <item><description>Global (<see cref="Reply"/> y similares): las peticiones de rutas sin cola propia consumen esta cola en
/// orden de llegada.</description></item>
/// </list>
/// Si no hay respuesta preparada, la llamada falla con <see cref="InvalidOperationException"/> para que una petición
/// inesperada no pase inadvertida.
/// </summary>
public sealed class FakeApiHandler : HttpMessageHandler
{
    public static readonly Guid AnaId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BeaId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid CarlaId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    /// <summary>Caducidad por defecto del token de acceso: 15 minutos después de la hora del reloj falso de las pruebas.</summary>
    public static readonly DateTimeOffset DefaultExpiry = new(2026, 11, 13, 10, 15, 0, TimeSpan.Zero);

    private const string ApiPrefix = "/api/v1/";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    /// <summary>Protege colas y registro: las peticiones pueden llegar desde varios hilos (renovaciones en segundo plano).</summary>
    private readonly Lock _sync = new();
    private readonly List<ApiCall> _calls = [];
    private readonly Queue<Step> _steps = new();
    private readonly Dictionary<string, Queue<Step>> _routes = new(StringComparer.Ordinal);

    /// <summary>Copia de las peticiones recibidas, en orden de llegada. <see cref="ApiCall.Body"/> es el JSON enviado tal cual.</summary>
    public IReadOnlyList<ApiCall> Calls
    {
        get
        {
            lock (_sync) return _calls.ToArray();
        }
    }

    /// <summary>Respuestas dedicadas a un endpoint (p. ej. <c>auth/logout</c>), sin depender del orden de llegada.</summary>
    public FakeApiRoute Route(string endpoint) => new(this, ApiPrefix + endpoint.TrimStart('/'));

    /// <summary>Peticiones recibidas a un endpoint (p. ej. <c>auth/logout</c>), en orden.</summary>
    public IReadOnlyList<ApiCall> CallsTo(string endpoint) =>
        Calls.Where(c => c.Path == ApiPrefix + endpoint.TrimStart('/')).ToList();

    public FakeApiHandler Reply(HttpStatusCode status, string? json = null, TimeSpan? retryAfter = null) =>
        Enqueue(null, ReplyStep(status, json, "application/json", retryAfter));

    /// <summary>Respuesta <c>application/problem+json</c> con <c>code</c> y, opcionalmente, <c>errors</c>.</summary>
    public FakeApiHandler ReplyProblem(HttpStatusCode status, string? code, object? errors = null, TimeSpan? retryAfter = null) =>
        Enqueue(null, ProblemStep(status, code, errors, retryAfter));

    /// <summary>Respuesta <c>text/html</c> sin contrato JSON (p. ej. la página de error de la plataforma de hospedaje).</summary>
    public FakeApiHandler ReplyHtml(HttpStatusCode status) => Enqueue(null, HtmlStep(status));

    /// <summary>Falla la petición con una excepción (de transporte o inesperada).</summary>
    public FakeApiHandler Fail(Exception error) => Enqueue(null, FailStep(error));

    /// <summary>Avisa en <paramref name="started"/> y responde solo cuando se completa <paramref name="release"/>.</summary>
    public FakeApiHandler Hold(TaskCompletionSource started, TaskCompletionSource release, HttpStatusCode status, string? json = null) =>
        Enqueue(null, HoldStep(started, release, status, json));

    /// <summary>Avisa en <paramref name="started"/> y espera hasta que quien llama cancele la petición.</summary>
    public FakeApiHandler HoldUntilCancelled(TaskCompletionSource started) =>
        Enqueue(null, HoldUntilCancelledStep(started));

    /// <summary>
    /// Respuesta JSON cuyo contenido ejecuta <paramref name="onReleased"/> una sola vez, al liberar la respuesta. Quien la
    /// consume (<see cref="Conexion"/>) la libera justo después de leer y deserializar el cuerpo, así que el hook corre
    /// cuando el servidor ya contestó y antes de que la llamada termine.
    /// </summary>
    public FakeApiHandler ReplyJsonThenRelease(HttpStatusCode status, string json, Action onReleased) =>
        Enqueue(null, _ => Task.FromResult(new HttpResponseMessage(status) { Content = new ReleaseNotifyingContent(json, onReleased) }));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        Step step;
        lock (_sync)
        {
            _calls.Add(new ApiCall(request.Method, path, request.Headers.Authorization?.ToString(), body, request.RequestUri!.Query));
            var queue = _routes.TryGetValue(path, out var routed) ? routed : _steps;
            if (queue.Count == 0) throw new InvalidOperationException($"Llamada no prevista: {request.Method} {request.RequestUri}.");
            step = queue.Dequeue();
        }
        return await step(cancellationToken);
    }

    internal FakeApiHandler Enqueue(string? path, Step step)
    {
        lock (_sync)
        {
            if (path is null)
            {
                _steps.Enqueue(step);
                return this;
            }
            if (!_routes.TryGetValue(path, out var queue)) _routes[path] = queue = new Queue<Step>();
            queue.Enqueue(step);
            return this;
        }
    }

    /// <summary>Contenido JSON que avisa al liberarse; <see cref="HttpContent.Dispose(bool)"/> solo ejecuta el aviso una vez.</summary>
    private sealed class ReleaseNotifyingContent : HttpContent
    {
        private readonly byte[] _bytes;
        private readonly Action _onReleased;
        private int _released;

        public ReleaseNotifyingContent(string json, Action onReleased)
        {
            _bytes = Encoding.UTF8.GetBytes(json);
            _onReleased = onReleased;
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes, 0, _bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = _bytes.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _released, 1) == 0) _onReleased();
            base.Dispose(disposing);
        }
    }

    internal static Step ReplyStep(HttpStatusCode status, string? json, string mediaType, TimeSpan? retryAfter) =>
        _ => Task.FromResult(Build(status, json, mediaType, retryAfter));

    internal static Step ProblemStep(HttpStatusCode status, string? code, object? errors, TimeSpan? retryAfter)
    {
        var body = new Dictionary<string, object?> { ["title"] = "Error", ["status"] = (int)status };
        if (code is not null) body["code"] = code;
        if (errors is not null) body["errors"] = errors;
        var json = JsonSerializer.Serialize(body, JsonOptions);
        return ReplyStep(status, json, "application/problem+json", retryAfter);
    }

    internal static Step HtmlStep(HttpStatusCode status) =>
        ReplyStep(status, "<html><head><title>Error</title></head><body>Servicio no disponible</body></html>", "text/html", null);

    internal static Step FailStep(Exception error) => _ => Task.FromException<HttpResponseMessage>(error);

    internal static Step HoldStep(TaskCompletionSource started, TaskCompletionSource release, HttpStatusCode status, string? json) =>
        async _ =>
        {
            started.TrySetResult();
            await release.Task;
            return Build(status, json, "application/json", null);
        };

    internal static Step HoldUntilCancelledStep(TaskCompletionSource started) =>
        async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Build(HttpStatusCode.OK, null, "application/json", null);
        };

    private static HttpResponseMessage Build(HttpStatusCode status, string? json, string mediaType, TimeSpan? retryAfter)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(json ?? string.Empty, Encoding.UTF8, mediaType)
        };
        if (retryAfter is { } wait) response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        return response;
    }

    /// <summary>JSON de <c>AuthResponse</c> (alta, acceso y renovación), en camelCase como la API.</summary>
    public static string AuthJson(Guid? accountId = null, string email = "ana@studyflow.test", string displayName = "Ana",
        string? accessToken = "access-1", string refreshToken = "refresh-1", DateTimeOffset? expiresAtUtc = null,
        bool? emailConfirmed = null) =>
        JsonSerializer.Serialize(WithEmailConfirmed(new Dictionary<string, object?>
        {
            ["accountId"] = accountId ?? AnaId,
            ["email"] = email,
            ["displayName"] = displayName,
            ["accessToken"] = accessToken,
            ["accessTokenExpiresAtUtc"] = expiresAtUtc ?? DefaultExpiry,
            ["refreshToken"] = refreshToken
        }, emailConfirmed), JsonOptions);

    /// <summary>JSON de <c>AccountProfileResponse</c> (<c>GET</c> y <c>PUT /me</c>).</summary>
    public static string ProfileJson(Guid? accountId = null, string email = "ana@studyflow.test", string displayName = "Ana",
        bool? emailConfirmed = null) =>
        JsonSerializer.Serialize(WithEmailConfirmed(new Dictionary<string, object?>
        {
            ["accountId"] = accountId ?? AnaId,
            ["email"] = email,
            ["displayName"] = displayName
        }, emailConfirmed), JsonOptions);

    /// <summary>Con <paramref name="emailConfirmed"/> null el campo no se envía (servidor anterior a la confirmación del correo).</summary>
    private static Dictionary<string, object?> WithEmailConfirmed(Dictionary<string, object?> body, bool? emailConfirmed)
    {
        if (emailConfirmed is { } confirmed) body["emailConfirmed"] = confirmed;
        return body;
    }

    /// <summary>Una petición recibida: método, ruta sin servidor, cabecera Authorization y cuerpo.</summary>
    /// <summary>Una petición recibida: método, ruta sin servidor, cabecera Authorization, cuerpo y consulta (con «?», o vacía).</summary>
    public sealed record ApiCall(HttpMethod Method, string Path, string? Authorization, string Body, string Query = "");

    internal delegate Task<HttpResponseMessage> Step(CancellationToken cancellationToken);
}

/// <summary>Respuestas de una ruta concreta de <see cref="FakeApiHandler"/>; cada método añade una respuesta a su cola.</summary>
public sealed class FakeApiRoute
{
    private readonly FakeApiHandler _owner;
    private readonly string _path;

    internal FakeApiRoute(FakeApiHandler owner, string path)
    {
        _owner = owner;
        _path = path;
    }

    public FakeApiRoute Reply(HttpStatusCode status, string? json = null, TimeSpan? retryAfter = null)
    {
        _owner.Enqueue(_path, FakeApiHandler.ReplyStep(status, json, "application/json", retryAfter));
        return this;
    }

    public FakeApiRoute ReplyProblem(HttpStatusCode status, string? code, object? errors = null, TimeSpan? retryAfter = null)
    {
        _owner.Enqueue(_path, FakeApiHandler.ProblemStep(status, code, errors, retryAfter));
        return this;
    }

    public FakeApiRoute ReplyHtml(HttpStatusCode status)
    {
        _owner.Enqueue(_path, FakeApiHandler.HtmlStep(status));
        return this;
    }

    public FakeApiRoute Fail(Exception error)
    {
        _owner.Enqueue(_path, FakeApiHandler.FailStep(error));
        return this;
    }

    public FakeApiRoute Hold(TaskCompletionSource started, TaskCompletionSource release, HttpStatusCode status, string? json = null)
    {
        _owner.Enqueue(_path, FakeApiHandler.HoldStep(started, release, status, json));
        return this;
    }

    public FakeApiRoute HoldUntilCancelled(TaskCompletionSource started)
    {
        _owner.Enqueue(_path, FakeApiHandler.HoldUntilCancelledStep(started));
        return this;
    }
}

/// <summary>Límite de seguridad para esperar a dobles retenidos: si el producto se bloquea, el test falla en vez de colgarse.</summary>
public static class SafetyNet
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Almacén de sesión en memoria con contadores. <see cref="SaveSucceeds"/> simula un guardado que falla;
/// <see cref="ReadFails"/> simula una lectura que falla (<see cref="AccountSessionLoadStatus.ReadFailed"/>) sin tocar lo guardado.
/// </summary>
public sealed class FakeAccountSessionStore : IAccountSessionStore
{
    public AccountSession? Session { get; set; }
    public Guid? LastLinked { get; set; }
    public bool SaveSucceeds { get; set; } = true;
    /// <summary>Si es true, <see cref="LoadAsync"/> responde <see cref="AccountSessionLoadStatus.ReadFailed"/>.</summary>
    public bool ReadFails { get; set; }
    /// <summary>Lecturas recibidas, también las fallidas.</summary>
    public int LoadCount { get; private set; }
    /// <summary>Llamadas a <see cref="SaveAsync"/>, también las que fallan.</summary>
    public int SaveCount { get; private set; }
    /// <summary>Llamadas a <see cref="ClearAsync"/>.</summary>
    public int ClearCount { get; private set; }

    public Task<AccountSessionLoadResult> LoadAsync()
    {
        LoadCount++;
        if (ReadFails) return Task.FromResult(AccountSessionLoadResult.ReadFailed);
        return Task.FromResult(Session is null ? AccountSessionLoadResult.NoSession : AccountSessionLoadResult.Loaded(Session));
    }

    public Task<bool> SaveAsync(AccountSession session)
    {
        SaveCount++;
        if (!SaveSucceeds) return Task.FromResult(false);
        Session = session;
        return Task.FromResult(true);
    }

    public Task ClearAsync()
    {
        ClearCount++;
        Session = null;
        return Task.CompletedTask;
    }

    public Guid? GetLastLinkedAccountId() => LastLinked;

    public void SetLastLinkedAccountId(Guid accountId) => LastLinked = accountId;

    public void ForgetLastLinkedAccountId() => LastLinked = null;
}

/// <summary>
/// Sustituye a <see cref="IAccountService"/> en los ViewModels. Los resultados de alta, acceso y confirmación se
/// preparan en colas; si una cola está vacía la llamada falla, para detectar llamadas no previstas.
/// Las puertas (<see cref="OperationGate"/>, <see cref="CurrentGate"/>, <see cref="LogoutGate"/>) retienen la llamada
/// hasta que el test las completa; sus <c>...Started</c> avisan de que la llamada ya está en curso.
/// </summary>
public sealed class FakeAccountService : IAccountService
{
    public AccountInfo? Current { get; set; }
    public Exception? GetCurrentError { get; set; }
    public int GetCurrentCalls { get; private set; }

    public Queue<AccountResult> RegisterResults { get; } = new();
    public Queue<AccountResult> LoginResults { get; } = new();
    public Queue<AccountResult> ConfirmResults { get; } = new();
    public List<(string Email, string Password, string DisplayName, bool ConfirmSwitch)> RegisterCalls { get; } = [];
    public List<(string Email, string Password)> LoginCalls { get; } = [];
    public List<PendingAccountSwitch> Confirmed { get; } = [];
    public List<PendingAccountSwitch> Cancelled { get; } = [];
    public int LogoutCalls { get; private set; }

    /// <summary>Si no es null, las altas y accesos esperan a esta tarea antes de responder (ignoran el token).</summary>
    public TaskCompletionSource? OperationGate { get; set; }
    /// <summary>Se completa al entrar en un alta o acceso: el test sabe que la operación está en curso.</summary>
    public TaskCompletionSource OperationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Si no es null, <see cref="GetCurrentAsync"/> espera a esta tarea antes de responder.</summary>
    public TaskCompletionSource? CurrentGate { get; set; }
    /// <summary>Se completa al entrar en <see cref="GetCurrentAsync"/>.</summary>
    public TaskCompletionSource CurrentStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Si no es null, <see cref="LogoutAsync"/> espera a esta tarea después de cerrar la sesión.</summary>
    public TaskCompletionSource? LogoutGate { get; set; }
    /// <summary>Se completa al entrar en <see cref="LogoutAsync"/>.</summary>
    public TaskCompletionSource LogoutStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<AccountInfo?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        GetCurrentCalls++;
        CurrentStarted.TrySetResult();
        if (CurrentGate is { } gate) await gate.Task;
        if (GetCurrentError is { } error) throw error;
        return Current;
    }

    public async Task<AccountResult> RegisterAsync(string email, string password, string displayName,
        bool confirmAccountSwitch = false, CancellationToken cancellationToken = default)
    {
        RegisterCalls.Add((email, password, displayName, confirmAccountSwitch));
        return await NextAsync(RegisterResults);
    }

    public async Task<AccountResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        LoginCalls.Add((email, password));
        return await NextAsync(LoginResults);
    }

    public Task<AccountResult> ConfirmAccountSwitchAsync(PendingAccountSwitch pending, CancellationToken cancellationToken = default)
    {
        Confirmed.Add(pending);
        return Task.FromResult(Dequeue(ConfirmResults));
    }

    public Task CancelAccountSwitchAsync(PendingAccountSwitch pending)
    {
        Cancelled.Add(pending);
        return Task.CompletedTask;
    }

    /// <summary>Cierra la sesión simulada: la cuenta actual pasa a null.</summary>
    public async Task LogoutAsync()
    {
        LogoutCalls++;
        Current = null;
        LogoutStarted.TrySetResult();
        if (LogoutGate is { } gate) await gate.Task;
    }

    public Task<AccountResult> UpdateDisplayNameAsync(string displayName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<AccessTokenResult> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Resultados de <see cref="DeleteAccountAsync"/> en orden.</summary>
    public Queue<AccountResult> DeleteResults { get; } = new();
    /// <summary>Contraseña de cada llamada a <see cref="DeleteAccountAsync"/>.</summary>
    public List<string> DeletePasswords { get; } = [];
    /// <summary>Si no es null, <see cref="DeleteAccountAsync"/> espera a esta tarea antes de responder (ignora el token).</summary>
    public TaskCompletionSource? DeleteGate { get; set; }
    /// <summary>Se completa al entrar en <see cref="DeleteAccountAsync"/>.</summary>
    public TaskCompletionSource DeleteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Se invoca justo antes de responder, como el servicio real, que avisa del cambio de cuenta antes de devolver.</summary>
    public Action? OnDelete { get; set; }

    public async Task<AccountResult> DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        DeletePasswords.Add(password);
        DeleteStarted.TrySetResult();
        if (DeleteGate is { } gate) await gate.Task;
        OnDelete?.Invoke();
        return Dequeue(DeleteResults);
    }

    /// <summary>Resultados de <see cref="RequestPasswordResetAsync"/> en orden.</summary>
    public Queue<AccountResult> PasswordResetRequestResults { get; } = new();
    /// <summary>Email de cada llamada a <see cref="RequestPasswordResetAsync"/>.</summary>
    public List<string> PasswordResetRequestCalls { get; } = [];
    /// <summary>Resultados de <see cref="ResetPasswordAsync"/> en orden.</summary>
    public Queue<AccountResult> ResetPasswordResults { get; } = new();
    public List<(string Email, string Code, string NewPassword)> ResetPasswordCalls { get; } = [];
    /// <summary>Resultados de <see cref="RequestEmailConfirmationAsync"/> en orden.</summary>
    public Queue<AccountResult> EmailConfirmationRequestResults { get; } = new();
    public int EmailConfirmationRequestCalls { get; private set; }
    /// <summary>Resultados de <see cref="ConfirmEmailAsync"/> en orden.</summary>
    public Queue<AccountResult> ConfirmEmailResults { get; } = new();
    /// <summary>Código de cada llamada a <see cref="ConfirmEmailAsync"/>.</summary>
    public List<string> ConfirmEmailCodes { get; } = [];

    public async Task<AccountResult> RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default)
    {
        PasswordResetRequestCalls.Add(email);
        return await NextAsync(PasswordResetRequestResults);
    }

    public async Task<AccountResult> ResetPasswordAsync(string email, string code, string newPassword,
        CancellationToken cancellationToken = default)
    {
        ResetPasswordCalls.Add((email, code, newPassword));
        return await NextAsync(ResetPasswordResults);
    }

    /// <summary>Con éxito y cuenta en el resultado, <see cref="Current"/> pasa a ser esa cuenta (como el servicio real).</summary>
    public async Task<AccountResult> RequestEmailConfirmationAsync(CancellationToken cancellationToken = default)
    {
        EmailConfirmationRequestCalls++;
        return Track(await NextAsync(EmailConfirmationRequestResults));
    }

    /// <summary>Con éxito y cuenta en el resultado, <see cref="Current"/> pasa a ser esa cuenta (como el servicio real).</summary>
    public async Task<AccountResult> ConfirmEmailAsync(string code, CancellationToken cancellationToken = default)
    {
        ConfirmEmailCodes.Add(code);
        return Track(await NextAsync(ConfirmEmailResults));
    }

    private AccountResult Track(AccountResult result)
    {
        if (result is { IsSuccess: true, Account: { } account }) Current = account;
        return result;
    }

    private async Task<AccountResult> NextAsync(Queue<AccountResult> results)
    {
        OperationStarted.TrySetResult();
        if (OperationGate is { } gate) await gate.Task;
        return Dequeue(results);
    }

    private static AccountResult Dequeue(Queue<AccountResult> results) =>
        results.Count > 0 ? results.Dequeue() : throw new InvalidOperationException("Resultado de cuenta no preparado.");
}
