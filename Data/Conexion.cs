using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using StudyFlow.Models;

namespace StudyFlow.Data;

/// <summary>
/// Única clase que llama a la API ASP.NET Core (/api/v1). No guarda tokens: los métodos autenticados reciben el
/// token de acceso. Todo fallo sale como <see cref="ApiException"/>; la cancelación del llamador, como
/// <see cref="OperationCanceledException"/>. Nunca registra emails, contraseñas ni tokens.
/// </summary>
public sealed class Conexion
{
    /// <summary>Límite de cada petición, incluida la lectura de la respuesta.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private const string ApiPrefix = "api/v1/";
    private readonly HttpClient _http;
    private readonly IConnectivity _connectivity;
    private readonly ILogger<Conexion> _logger;

    /// <param name="httpClient">Cliente compartido durante toda la vida de la app; Conexion no lo libera.</param>
    /// <param name="serverAddress">Raíz HTTPS del servidor o null si no hay servidor configurado.</param>
    /// <exception cref="ArgumentException">Si la dirección no es una URL absoluta HTTPS.</exception>
    public Conexion(HttpClient httpClient, IConnectivity connectivity, ILogger<Conexion> logger, Uri? serverAddress)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(connectivity);
        ArgumentNullException.ThrowIfNull(logger);
        _http = httpClient;
        _connectivity = connectivity;
        _logger = logger;
        ServerAddress = NormalizeServerAddress(serverAddress);
    }

    /// <summary>
    /// Dirección elegida al compilar con la propiedad MSBuild <c>ApiBaseUrl</c> (ver <c>StudyFlow.csproj</c>).
    /// Sin valor: la API local en Debug y ningún servidor en Release.
    /// </summary>
    public static Uri? DefaultServerAddress => FromBuildSetting(BuildApiConfig.ServerAddress);

    /// <summary>Texto vacío = sin servidor. La validación (HTTPS, sin consulta) la hace el constructor.</summary>
    internal static Uri? FromBuildSetting(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : new Uri(value, UriKind.Absolute);

    /// <summary>Raíz del servidor (siempre HTTPS y acabada en «/») o null si no está configurado.</summary>
    public Uri? ServerAddress { get; }

    public bool IsConfigured => ServerAddress is not null;

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("auth/register", HttpMethod.Post, null,
            JsonContent.Create(request, ApiJsonContext.Default.RegisterRequest),
            ApiJsonContext.Default.AuthResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "auth/register");
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("auth/login", HttpMethod.Post, null,
            JsonContent.Create(request, ApiJsonContext.Default.LoginRequest),
            ApiJsonContext.Default.AuthResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "auth/login");
    }

    /// <summary>
    /// Rota el token de refresco: el que se envía deja de valer si la llamada llega al servidor. Por eso conviene no
    /// cancelarla una vez enviada (<see cref="RequestTimeout"/> ya la acota) y guardar siempre su respuesta.
    /// </summary>
    public async Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        var response = await SendAsync("auth/refresh", HttpMethod.Post, null,
            JsonContent.Create(new RefreshTokenRequest(refreshToken), ApiJsonContext.Default.RefreshTokenRequest),
            ApiJsonContext.Default.AuthResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "auth/refresh");
    }

    /// <summary>Revoca la sesión remota del token de refresco (idempotente, sin token de acceso).</summary>
    public Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        return SendAsync<AuthResponse>("auth/logout", HttpMethod.Post, null,
            JsonContent.Create(new RefreshTokenRequest(refreshToken), ApiJsonContext.Default.RefreshTokenRequest),
            null, cancellationToken);
    }

    public async Task<AccountProfileResponse> GetMeAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("me", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.AccountProfileResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me");
    }

    public async Task<AccountProfileResponse> UpdateMeAsync(string accessToken, UpdateProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("me", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.UpdateProfileRequest),
            ApiJsonContext.Default.AccountProfileResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me");
    }

    // Recuperación de la contraseña y confirmación del correo.

    /// <summary>
    /// Pide un código de recuperación (202 sin cuerpo, exista o no la cuenta). Errores esperables: 400
    /// <c>validation_failed</c> y 429.
    /// </summary>
    public Task RequestPasswordResetAsync(PasswordResetRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<AccountProfileResponse>("auth/password-reset", HttpMethod.Post, null,
            JsonContent.Create(request, ApiJsonContext.Default.PasswordResetRequest), null, cancellationToken);
    }

    /// <summary>
    /// Cambia la contraseña con el código (204) y revoca todas las sesiones de la cuenta. Errores esperables: 400
    /// <c>validation_failed</c>, 400 <c>invalid_code</c> y 429.
    /// </summary>
    public Task ConfirmPasswordResetAsync(PasswordResetConfirmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<AccountProfileResponse>("auth/password-reset/confirm", HttpMethod.Post, null,
            JsonContent.Create(request, ApiJsonContext.Default.PasswordResetConfirmRequest), null, cancellationToken);
    }

    /// <summary>Envía un código de confirmación del correo (202). Errores esperables: 409 <c>email_already_confirmed</c>, 401, 429.</summary>
    public Task RequestEmailConfirmationAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<AccountProfileResponse>("me/email-confirmation", HttpMethod.Post, accessToken, null, null,
            cancellationToken);
    }

    /// <summary>
    /// Confirma el correo con el código (ya normalizado); idempotente si ya estaba confirmado. Errores esperables: 400
    /// <c>validation_failed</c>, 400 <c>invalid_code</c>, 401, 429.
    /// </summary>
    public async Task<AccountProfileResponse> ConfirmEmailAsync(string accessToken, string code,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(code);
        const string route = "me/email-confirmation/confirm";
        var response = await SendAsync(route, HttpMethod.Post, accessToken,
            JsonContent.Create(new ConfirmEmailRequest(code), ApiJsonContext.Default.ConfirmEmailRequest),
            ApiJsonContext.Default.AccountProfileResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    // Invitaciones y amistades. En los registros se usa la plantilla de la ruta, nunca los identificadores.

    /// <summary>Crea un código nuevo y revoca el anterior. El código en claro solo llega en esta respuesta.</summary>
    public async Task<CreateInvitationResponse> CreateInvitationAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("invitations", HttpMethod.Post, accessToken, null,
            ApiJsonContext.Default.CreateInvitationResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "invitations");
    }

    public async Task<InvitationStatusResponse> GetCurrentInvitationAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("invitations/current", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.InvitationStatusResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "invitations/current");
    }

    public Task RevokeCurrentInvitationAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<InvitationStatusResponse>("invitations/current", HttpMethod.Delete, accessToken, null, null,
            cancellationToken);
    }

    /// <summary>Canjea un código (ya normalizado) y crea una solicitud pendiente para su dueño.</summary>
    public async Task<FriendRequestItem> SendFriendRequestAsync(string accessToken, string code,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(code);
        var response = await SendAsync("friend-requests", HttpMethod.Post, accessToken,
            JsonContent.Create(new SendFriendRequestRequest(code), ApiJsonContext.Default.SendFriendRequestRequest),
            ApiJsonContext.Default.FriendRequestItem, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "friend-requests");
    }

    public async Task<FriendRequestsResponse> GetFriendRequestsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("friend-requests", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.FriendRequestsResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "friend-requests");
    }

    public async Task<FriendItem> AcceptFriendRequestAsync(string accessToken, Guid requestId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "friend-requests/{id}/accept";
        var response = await SendAsync($"friend-requests/{requestId:D}/accept", HttpMethod.Post, accessToken, null,
            ApiJsonContext.Default.FriendItem, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    public Task RejectFriendRequestAsync(string accessToken, Guid requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<FriendItem>($"friend-requests/{requestId:D}/reject", HttpMethod.Post, accessToken, null, null,
            cancellationToken, "friend-requests/{id}/reject");
    }

    /// <summary>Cancela una solicitud enviada por esta cuenta.</summary>
    public Task CancelFriendRequestAsync(string accessToken, Guid requestId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<FriendItem>($"friend-requests/{requestId:D}", HttpMethod.Delete, accessToken, null, null,
            cancellationToken, "friend-requests/{id}");
    }

    public async Task<FriendsResponse> GetFriendsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("friends", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.FriendsResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "friends");
    }

    /// <summary>Elimina la amistad (idempotente: 204 aunque ya no existiera).</summary>
    public Task RemoveFriendAsync(string accessToken, Guid friendAccountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<FriendItem>($"friends/{friendAccountId:D}", HttpMethod.Delete, accessToken, null, null,
            cancellationToken, "friends/{accountId}");
    }

    // Privacidad, bloqueos, reportes y eliminación de cuenta (tramo C).

    public async Task<PrivacySettingsResponse> GetPrivacyAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("me/privacy", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.PrivacySettingsResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me/privacy");
    }

    public async Task<PrivacySettingsResponse> UpdatePrivacyAsync(string accessToken, UpdatePrivacyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("me/privacy", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.UpdatePrivacyRequest),
            ApiJsonContext.Default.PrivacySettingsResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me/privacy");
    }

    /// <summary>
    /// Elimina la cuenta de forma irreversible (204). Errores esperables: 400 <c>invalid_password</c>, 401
    /// <c>locked_out</c> (mismo estado que el acceso), 429.
    /// </summary>
    public Task DeleteAccountAsync(string accessToken, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(password);
        return SendAsync<AccountProfileResponse>("me/delete", HttpMethod.Post, accessToken,
            JsonContent.Create(new DeleteAccountRequest(password), ApiJsonContext.Default.DeleteAccountRequest),
            null, cancellationToken);
    }

    public async Task<BlockedAccountsResponse> GetBlockedAccountsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("blocks", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.BlockedAccountsResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "blocks");
    }

    /// <summary>Bloquea (idempotente). 404 <c>account_not_found</c> si no hay relación actual; 409 <c>block_limit_reached</c>.</summary>
    public async Task<BlockedAccountItem> BlockAccountAsync(string accessToken, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "blocks/{accountId}";
        var response = await SendAsync($"blocks/{accountId:D}", HttpMethod.Put, accessToken, null,
            ApiJsonContext.Default.BlockedAccountItem, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>Desbloquea (idempotente: 204 aunque no estuviera bloqueada).</summary>
    public Task UnblockAccountAsync(string accessToken, Guid accountId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<BlockedAccountItem>($"blocks/{accountId:D}", HttpMethod.Delete, accessToken, null, null,
            cancellationToken, "blocks/{accountId}");
    }

    /// <summary>Reporta una cuenta (204; un reporte abierto repetido no se duplica). 404 <c>account_not_found</c>.</summary>
    public Task ReportAccountAsync(string accessToken, CreateReportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<BlockedAccountItem>("reports", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.CreateReportRequest), null, cancellationToken);
    }

    // Publicaciones, vitrina, perfil de amistades, actividad y reacciones (etapa 3).

    /// <summary>
    /// Publica un logro o una meta semanal (idempotente): 201 si se crea; 200 con la existente si ya había una con ese
    /// <c>id</c> o con la misma clave natural. Errores: 400 (validación, <c>invalid_achievement</c>), 409 <c>conflict</c>
    /// (el id es de otra cuenta) y 409 <c>post_limit</c>.
    /// </summary>
    public async Task<PostDto> CreatePostAsync(string accessToken, CreatePostRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("me/posts", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.CreatePostRequest),
            ApiJsonContext.Default.PostDto, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me/posts");
    }

    /// <summary>Publicaciones propias: todas las de logro y las 20 metas más recientes (o solo logros con <paramref name="kind"/>).</summary>
    public async Task<PostsResponse> GetMyPostsAsync(string accessToken, SocialPostKind? kind = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var endpoint = kind is { } k ? $"me/posts?kind={PostKinds.ToApiValue(k)}" : "me/posts";
        var response = await SendAsync(endpoint, HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.PostsResponse, cancellationToken, "me/posts").ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me/posts");
    }

    /// <summary>Retira una publicación propia (204 siempre, idempotente). Borra sus reacciones y la quita de la vitrina.</summary>
    public Task DeletePostAsync(string accessToken, Guid postId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<PostDto>($"me/posts/{postId:D}", HttpMethod.Delete, accessToken, null, null,
            cancellationToken, "me/posts/{id}");
    }

    /// <summary>Sustituye la vitrina (≤ 3 logros ya publicados). 400 <c>not_shared</c> si alguno no tiene publicación.</summary>
    public async Task<ShowcaseResponse> UpdateShowcaseAsync(string accessToken, UpdateShowcaseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("me/showcase", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.UpdateShowcaseRequest),
            ApiJsonContext.Default.ShowcaseResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "me/showcase");
    }

    /// <summary>Vitrina y logros compartidos de una amistad. 404 <c>not_found</c> sin amistad actual o con bloqueo.</summary>
    public async Task<FriendProfileResponse> GetFriendProfileAsync(string accessToken, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "friends/{accountId}/profile";
        var response = await SendAsync($"friends/{accountId:D}/profile", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.FriendProfileResponse, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>
    /// Página de la actividad (propias y de amistades actuales, de más reciente a más antigua). <paramref name="before"/>
    /// es el <c>nextCursor</c> opaco de la página anterior; uno no válido responde 400 <c>invalid_cursor</c>.
    /// </summary>
    /// <param name="limit">1–50; null usa el valor del servidor (20).</param>
    public async Task<FeedResponse> GetFeedAsync(string accessToken, string? before = null, int? limit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        if (limit is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(limit), limit, "El límite va de 1 a 50.");
        var query = new List<string>(2);
        if (!string.IsNullOrEmpty(before)) query.Add("before=" + Uri.EscapeDataString(before));
        if (limit is { } l) query.Add("limit=" + l.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var endpoint = query.Count == 0 ? "feed" : "feed?" + string.Join('&', query);
        var response = await SendAsync(endpoint, HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.FeedResponse, cancellationToken, "feed").ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "feed");
    }

    /// <summary>
    /// Pone o sustituye la reacción propia. 404 <c>not_found</c> si no es visible; 400 <c>own_post</c> o
    /// <c>invalid_reaction</c>.
    /// </summary>
    public async Task<ReactionSummaryDto> SetReactionAsync(string accessToken, Guid postId, SetReactionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        const string route = "posts/{id}/reaction";
        var response = await SendAsync($"posts/{postId:D}/reaction", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.SetReactionRequest),
            ApiJsonContext.Default.ReactionSummaryDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>Retira la reacción propia (idempotente). 404 <c>not_found</c> si la publicación no es visible.</summary>
    public async Task<ReactionSummaryDto> DeleteReactionAsync(string accessToken, Guid postId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "posts/{id}/reaction";
        var response = await SendAsync($"posts/{postId:D}/reaction", HttpMethod.Delete, accessToken, null,
            ApiJsonContext.Default.ReactionSummaryDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    // Retos cooperativos (etapa 4). Un reto en el que no se participa ni se está invitado responde 404 not_found.

    /// <summary>
    /// Crea un reto (201). Errores: 400 <c>validation_failed</c>, <c>invalid_time_zone</c> o <c>not_friends</c>; 409
    /// <c>challenge_limit</c> o <c>participant_limit</c>; 429 (límite de creación).
    /// </summary>
    public async Task<ChallengeDto> CreateChallengeAsync(string accessToken, CreateChallengeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("challenges", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.CreateChallengeRequest),
            ApiJsonContext.Default.ChallengeDto, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "challenges");
    }

    /// <summary>Invitaciones pendientes, retos no terminados y los 20 terminados más recientes (cancelados incluidos).</summary>
    public async Task<ChallengesResponse> GetChallengesAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("challenges", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.ChallengesResponse, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "challenges");
    }

    /// <summary>Detalle de un reto (el servidor lo consolida si toca). 404 <c>not_found</c>.</summary>
    public async Task<ChallengeDto> GetChallengeAsync(string accessToken, Guid challengeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "challenges/{id}";
        var response = await SendAsync($"challenges/{challengeId:D}", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>
    /// Invita a amistades (solo organizador y antes del inicio). Errores: 403 <c>forbidden</c>, 409 <c>challenge_started</c>
    /// o <c>participant_limit</c>, 400 <c>not_friends</c>, 404 <c>not_found</c>.
    /// </summary>
    public async Task<ChallengeDto> InviteToChallengeAsync(string accessToken, Guid challengeId, InviteToChallengeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        const string route = "challenges/{id}/invitations";
        var response = await SendAsync($"challenges/{challengeId:D}/invitations", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.InviteToChallengeRequest),
            ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>Retira una invitación pendiente (idempotente; solo organizador y antes del inicio).</summary>
    public async Task<ChallengeDto> RevokeChallengeInvitationAsync(string accessToken, Guid challengeId, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "challenges/{id}/invitations/{accountId}";
        var response = await SendAsync($"challenges/{challengeId:D}/invitations/{accountId:D}", HttpMethod.Delete, accessToken,
            null, ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>
    /// Acepta la invitación con una meta. Errores: 409 <c>challenge_limit</c>, <c>challenge_started</c>,
    /// <c>account_blocked</c> o <c>blocked_by_account</c>; 404 <c>not_found</c>.
    /// </summary>
    public async Task<ChallengeDto> AcceptChallengeAsync(string accessToken, Guid challengeId, ChallengeGoalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        const string route = "challenges/{id}/accept";
        var response = await SendAsync($"challenges/{challengeId:D}/accept", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.ChallengeGoalRequest),
            ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>Rechaza la invitación (204, idempotente).</summary>
    public Task DeclineChallengeAsync(string accessToken, Guid challengeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        return SendAsync<ChallengeDto>($"challenges/{challengeId:D}/decline", HttpMethod.Post, accessToken, null, null,
            cancellationToken, "challenges/{id}/decline");
    }

    /// <summary>Cambia la meta propia antes del inicio. 409 <c>challenge_started</c>.</summary>
    public async Task<ChallengeDto> UpdateChallengeGoalAsync(string accessToken, Guid challengeId, ChallengeGoalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        const string route = "challenges/{id}/goal";
        var response = await SendAsync($"challenges/{challengeId:D}/goal", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.ChallengeGoalRequest),
            ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>
    /// Abandona el reto (idempotente). El organizador antes del inicio lo cancela para todos. Tras el fin, 409
    /// <c>challenge_ended</c>.
    /// </summary>
    public async Task<ChallengeDto> LeaveChallengeAsync(string accessToken, Guid challengeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "challenges/{id}/leave";
        var response = await SendAsync($"challenges/{challengeId:D}/leave", HttpMethod.Post, accessToken, null,
            ApiJsonContext.Default.ChallengeDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>
    /// Sustituye el conjunto de sesiones de este dispositivo en el reto y devuelve los segundos contados del participante.
    /// Errores: 409 <c>submission_closed</c> (fuera de la ventana o sin participar) o <c>challenge_not_started</c>; 404.
    /// </summary>
    public async Task<ContributionsResponse> PutChallengeContributionsAsync(string accessToken, Guid challengeId, Guid deviceId,
        PutContributionsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        const string route = "challenges/{id}/contributions/{deviceId}";
        var response = await SendAsync($"challenges/{challengeId:D}/contributions/{deviceId:D}", HttpMethod.Put, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.PutContributionsRequest),
            ApiJsonContext.Default.ContributionsResponse, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    // Salas de estudio (etapa 5). Una sala en la que no se está (o de la que se fue expulsado) responde 404 not_found.

    /// <summary>
    /// Crea una sala (201) con el código en claro. Errores: 400 <c>validation_failed</c>; 409 <c>room_limit</c>; 429.
    /// </summary>
    public async Task<RoomDto> CreateRoomAsync(string accessToken, CreateRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentNullException.ThrowIfNull(request);
        var response = await SendAsync("rooms", HttpMethod.Post, accessToken,
            JsonContent.Create(request, ApiJsonContext.Default.CreateRoomRequest),
            ApiJsonContext.Default.RoomDto, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "rooms");
    }

    /// <summary>Sala abierta en la que está la cuenta, o null (204) si no hay ninguna.</summary>
    public async Task<RoomDto?> GetCurrentRoomAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var response = await SendAsync("rooms/current", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.RoomDto, cancellationToken, allowNoContent: true).ConfigureAwait(false);
        return response is null ? null : EnsureComplete(response, response.IsComplete, "rooms/current");
    }

    /// <summary>
    /// Se une con un código (ya normalizado). Errores: 404 <c>invalid_code</c>; 403 <c>not_friends</c>; 409 <c>room_full</c>,
    /// <c>room_limit</c>, <c>removed</c>, <c>account_blocked</c> o <c>blocked_by_account</c>; 429.
    /// </summary>
    public async Task<RoomDto> JoinRoomAsync(string accessToken, string code, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        ArgumentException.ThrowIfNullOrEmpty(code);
        var response = await SendAsync("rooms/join", HttpMethod.Post, accessToken,
            JsonContent.Create(new JoinRoomRequest(code), ApiJsonContext.Default.JoinRoomRequest),
            ApiJsonContext.Default.RoomDto, cancellationToken).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, "rooms/join");
    }

    /// <summary>Estado de la sala. 404 <c>not_found</c>.</summary>
    public async Task<RoomDto> GetRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "rooms/{id}";
        var response = await SendAsync($"rooms/{roomId:D}", HttpMethod.Get, accessToken, null,
            ApiJsonContext.Default.RoomDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    /// <summary>Latido de presencia y estado de la sala (también el final de una sala terminada, durante 7 días). 404 <c>not_found</c>.</summary>
    public Task<RoomDto> SendRoomPresenceAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "presence", cancellationToken);

    /// <summary>Inicia la sala (solo organizador). 403 <c>forbidden</c>; 409 <c>invalid_state</c> o <c>not_enough_participants</c>.</summary>
    public Task<RoomDto> StartRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "start", cancellationToken);

    /// <summary>Pausa (solo organizador; idempotente si ya está en pausa). 403 <c>forbidden</c>; 409 <c>invalid_state</c>.</summary>
    public Task<RoomDto> PauseRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "pause", cancellationToken);

    /// <summary>Reanuda (solo organizador; idempotente si ya está en marcha). 403 <c>forbidden</c>; 409 <c>invalid_state</c>.</summary>
    public Task<RoomDto> ResumeRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "resume", cancellationToken);

    /// <summary>Termina la sala para todos (solo organizador; idempotente). 403 <c>forbidden</c>.</summary>
    public Task<RoomDto> EndRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "end", cancellationToken);

    /// <summary>Sale de la sala (idempotente) y devuelve su estado final para quien sale. Si sale el organizador, termina.</summary>
    public Task<RoomDto> LeaveRoomAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "leave", cancellationToken);

    /// <summary>Regenera el código (solo organizador y sala no terminada); invalida el anterior. 403 <c>forbidden</c>; 409; 429.</summary>
    public Task<RoomDto> RegenerateRoomCodeAsync(string accessToken, Guid roomId, CancellationToken cancellationToken = default) =>
        PostRoomActionAsync(accessToken, roomId, "code", cancellationToken);

    /// <summary>Expulsa a un participante (solo organizador; idempotente). 400 si es uno mismo; 403 <c>forbidden</c>.</summary>
    public async Task<RoomDto> RemoveRoomParticipantAsync(string accessToken, Guid roomId, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        const string route = "rooms/{id}/participants/{accountId}";
        var response = await SendAsync($"rooms/{roomId:D}/participants/{accountId:D}", HttpMethod.Delete, accessToken, null,
            ApiJsonContext.Default.RoomDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    private async Task<RoomDto> PostRoomActionAsync(string accessToken, Guid roomId, string action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        var route = "rooms/{id}/" + action;
        var response = await SendAsync($"rooms/{roomId:D}/{action}", HttpMethod.Post, accessToken, null,
            ApiJsonContext.Default.RoomDto, cancellationToken, route).ConfigureAwait(false);
        return EnsureComplete(response, response.IsComplete, route);
    }

    private static Uri? NormalizeServerAddress(Uri? address)
    {
        if (address is null) return null;
        // Solo HTTPS, también en Debug: la API local usa el certificado de desarrollo de ASP.NET Core.
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(address.Query) ||
            !string.IsNullOrEmpty(address.Fragment))
            throw new ArgumentException("La dirección del servidor debe ser una URL absoluta HTTPS sin consulta.", nameof(address));
        var root = address.GetLeftPart(UriPartial.Path);
        return new Uri(root.EndsWith('/') ? root : root + "/");
    }

    private Uri EnsureCanSend(string endpoint, string route)
    {
        if (ServerAddress is null)
        {
            _logger.LogDebug("API sin servidor configurado; no se llama a {Endpoint}.", route);
            throw new ApiException(ApiErrorKind.ServerNotConfigured, "No hay ningún servidor configurado.");
        }
        // Unknown no bloquea (plataformas sin información); Local sí, salvo que el servidor sea este equipo.
        var access = _connectivity.NetworkAccess;
        if (access is NetworkAccess.None || (access is NetworkAccess.Local && !ServerAddress.IsLoopback))
        {
            _logger.LogInformation("Sin red ({Access}); no se llama a {Endpoint}.", access, route);
            throw new ApiException(ApiErrorKind.NoNetwork, "El dispositivo no tiene conexión a Internet.");
        }
        return new Uri(ServerAddress, ApiPrefix + endpoint);
    }

    /// <summary>Envía la petición y lee la respuesta; con <paramref name="responseInfo"/> null no lee cuerpo.</summary>
    /// <param name="route">Nombre del endpoint para los registros (plantilla sin identificadores); por defecto, <paramref name="endpoint"/>.</param>
    /// <param name="allowNoContent">Un 204 devuelve null en vez de tratarse como respuesta fuera de contrato.</param>
    private async Task<TResponse> SendAsync<TResponse>(string endpoint, HttpMethod method, string? accessToken,
        HttpContent? content, JsonTypeInfo<TResponse>? responseInfo, CancellationToken cancellationToken, string? route = null,
        bool allowNoContent = false)
        where TResponse : class
    {
        var logRoute = route ?? endpoint;
        using (content)
        {
            using var request = new HttpRequestMessage(method, EnsureCanSend(endpoint, logRoute)) { Content = content };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (accessToken is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw await CreateErrorAsync(response, logRoute, timeout.Token).ConfigureAwait(false);
                if (responseInfo is null || (allowNoContent && response.StatusCode == HttpStatusCode.NoContent)) return null!;
                var value = await response.Content.ReadFromJsonAsync(responseInfo, timeout.Token).ConfigureAwait(false);
                return value ?? throw InvalidResponse(logRoute, (int)response.StatusCode, null);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Tiempo agotado en {Endpoint}.", logRoute);
                throw new ApiException(ApiErrorKind.Timeout, "El servidor no respondió a tiempo.", innerException: ex);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "No se pudo conectar con la API en {Endpoint}.", logRoute);
                throw new ApiException(ApiErrorKind.Unreachable, "No se pudo conectar con el servidor.", innerException: ex);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw InvalidResponse(logRoute, null, ex);
            }
        }
    }

    private async Task<ApiException> CreateErrorAsync(HttpResponseMessage response, string endpoint, CancellationToken token)
    {
        var status = (int)response.StatusCode;
        var problem = await ReadProblemAsync(response, endpoint, token).ConfigureAwait(false);
        var kind = response.StatusCode switch
        {
            HttpStatusCode.BadRequest => ApiErrorKind.Validation,
            HttpStatusCode.Unauthorized => ApiErrorKind.Unauthorized,
            HttpStatusCode.Forbidden => ApiErrorKind.Forbidden,
            HttpStatusCode.NotFound => ApiErrorKind.NotFound,
            HttpStatusCode.Conflict => ApiErrorKind.Conflict,
            HttpStatusCode.TooManyRequests => ApiErrorKind.TooManyRequests,
            _ when status >= 500 => ApiErrorKind.ServerError,
            _ => ApiErrorKind.InvalidResponse
        };
        var retryAfter = response.Headers.RetryAfter is { } header
            ? header.Delta ?? (header.Date is { } date ? date - DateTimeOffset.UtcNow : null)
            : null;
        // El code del servidor es un identificador fijo: se puede registrar sin exponer datos del usuario.
        _logger.LogWarning("La API respondió {Status} en {Endpoint} (code {Code}).", status, endpoint, problem?.Code);
        return new ApiException(kind, $"La API respondió {status}.", status, problem?.Code, problem?.Errors,
            retryAfter is { } wait && wait > TimeSpan.Zero ? wait : null);
    }

    private async Task<ApiProblemResponse?> ReadProblemAsync(HttpResponseMessage response, string endpoint, CancellationToken token)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not ("application/problem+json" or "application/json")) return null;
        try
        {
            return await response.Content.ReadFromJsonAsync(ApiJsonContext.Default.ApiProblemResponse, token).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            // Sin cuerpo legible el error se clasifica solo por el estado HTTP.
            _logger.LogDebug(ex, "Cuerpo de error ilegible en {Endpoint}.", endpoint);
            return null;
        }
    }

    private T EnsureComplete<T>(T response, bool isComplete, string endpoint) =>
        isComplete ? response : throw InvalidResponse(endpoint, 200, null);

    private ApiException InvalidResponse(string endpoint, int? status, Exception? inner)
    {
        _logger.LogWarning(inner, "Respuesta de la API fuera de contrato en {Endpoint}.", endpoint);
        return new ApiException(ApiErrorKind.InvalidResponse, "El servidor devolvió una respuesta no válida.", status,
            innerException: inner);
    }
}
