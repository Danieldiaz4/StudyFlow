namespace StudyFlow.Api.Options;

/// <summary>
/// Límite de peticiones por cuenta autenticada (claim <c>sub</c>) para los endpoints sociales, con cubos
/// independientes (opciones con nombre): crear códigos de invitación (<c>RateLimiting:Invitations</c>),
/// canjearlos (<c>RateLimiting:FriendRequests</c>, frena la adivinación de códigos) y un cubo holgado común
/// para el resto de operaciones sociales (<c>RateLimiting:Social</c>).
/// Sin cuenta identificable (no debería ocurrir tras la autorización) se agrupa por IP.
/// </summary>
public sealed class AccountRateLimitOptions
{
    /// <summary>Política y nombre de opciones de <c>POST /invitations</c>.</summary>
    public const string InvitationsPolicy = "account-invitations";
    public const string InvitationsSectionName = "RateLimiting:Invitations";

    /// <summary>Política y nombre de opciones de <c>POST /friend-requests</c>.</summary>
    public const string FriendRequestsPolicy = "account-friend-requests";
    public const string FriendRequestsSectionName = "RateLimiting:FriendRequests";

    /// <summary>
    /// Política y nombre de opciones del resto de endpoints sociales autenticados: <c>GET /friends</c>,
    /// <c>DELETE /friends/{id}</c>, <c>GET /friend-requests</c>, <c>accept</c>, <c>reject</c>,
    /// <c>DELETE /friend-requests/{id}</c>, <c>GET</c>/<c>DELETE /invitations/current</c>, <c>GET</c>/<c>PUT /me/privacy</c>
    /// <c>GET /blocks</c>, <c>PUT</c>/<c>DELETE /blocks/{id}</c> y los de la etapa 3 (<c>/me/posts</c>, <c>/me/showcase</c>,
    /// <c>/friends/{id}/profile</c>, <c>/feed</c>, <c>/posts/{id}/reaction</c>) (un solo cubo).
    /// </summary>
    public const string SocialPolicy = "account-social";
    public const string SocialSectionName = "RateLimiting:Social";

    /// <summary>Límite por defecto del cubo <see cref="SocialPolicy"/>.</summary>
    public const int SocialDefaultPermitLimit = 120;

    /// <summary>
    /// Política y nombre de opciones de <c>POST /me/delete</c> (verifica la contraseña; el bloqueo por intentos
    /// de Identity protege además la cuenta). Por defecto 5 por minuto.
    /// </summary>
    public const string AccountDeletionPolicy = "account-deletion";
    public const string AccountDeletionSectionName = "RateLimiting:AccountDeletion";
    public const int AccountDeletionDefaultPermitLimit = 5;

    /// <summary>Política y nombre de opciones de <c>POST /reports</c>. Por defecto 10 por hora.</summary>
    public const string ReportsPolicy = "account-reports";
    public const string ReportsSectionName = "RateLimiting:Reports";
    public const int ReportsDefaultPermitLimit = 10;
    public const int ReportsDefaultWindowSeconds = 3600;

    /// <summary>
    /// Política y nombre de opciones de <c>POST /me/email-confirmation</c> (cada petición puede enviar un correo).
    /// Por defecto 5 por hora.
    /// </summary>
    public const string EmailCodesPolicy = "account-email-codes";
    public const string EmailCodesSectionName = "RateLimiting:EmailCodes";
    public const int EmailCodesDefaultPermitLimit = 5;
    public const int EmailCodesDefaultWindowSeconds = 3600;

    /// <summary>
    /// Política y nombre de opciones de <c>POST /challenges</c> y <c>POST /challenges/{id}/invitations</c>.
    /// Por defecto 20 por hora.
    /// </summary>
    public const string ChallengesPolicy = "account-challenges";
    public const string ChallengesSectionName = "RateLimiting:Challenges";
    public const int ChallengesDefaultPermitLimit = 20;
    public const int ChallengesDefaultWindowSeconds = 3600;

    /// <summary>
    /// Política y nombre de opciones de <c>POST /rooms</c>, <c>POST /rooms/join</c> y <c>POST /rooms/{id}/code</c>
    /// (frena la adivinación de códigos). Por defecto 20 por hora.
    /// </summary>
    public const string RoomsPolicy = "account-rooms";
    public const string RoomsSectionName = "RateLimiting:Rooms";
    public const int RoomsDefaultPermitLimit = 20;
    public const int RoomsDefaultWindowSeconds = 3600;

    /// <summary>Política y nombre de opciones de <c>POST /rooms/{id}/presence</c> (latido cada ~5 s). Por defecto 40 por minuto.</summary>
    public const string RoomPresencePolicy = "account-room-presence";
    public const string RoomPresenceSectionName = "RateLimiting:RoomPresence";
    public const int RoomPresenceDefaultPermitLimit = 40;
    public const int RoomPresenceDefaultWindowSeconds = 60;

    public bool Enabled { get; set; } = true;
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}
