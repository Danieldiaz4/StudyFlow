namespace StudyFlow.Data;

/// <summary>Categoría de un fallo al llamar a la API.</summary>
public enum ApiErrorKind
{
    /// <summary>No hay dirección de servidor (Release sin despliegue): no se intenta la red.</summary>
    ServerNotConfigured,
    /// <summary>El dispositivo no tiene red: no se intenta la llamada.</summary>
    NoNetwork,
    /// <summary>No se pudo conectar (servidor caído, DNS, TLS...).</summary>
    Unreachable,
    /// <summary>Se agotó <see cref="Conexion.RequestTimeout"/>.</summary>
    Timeout,
    /// <summary>
    /// 401. Solo es un rechazo explícito de la sesión si además trae el <c>code</c> esperado
    /// (<see cref="ApiException.IsRejectedWith"/>); sin él puede venir de un proxy o de la plataforma de hospedaje.
    /// </summary>
    Unauthorized,
    /// <summary>403. La API no lo usa para la sesión: suele venir de la plataforma (servidor parado o sin cuota).</summary>
    Forbidden,
    /// <summary>400 (code <c>validation_failed</c> con <see cref="ApiException.FieldErrors"/>).</summary>
    Validation,
    /// <summary>409.</summary>
    Conflict,
    /// <summary>429; ver <see cref="ApiException.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>5xx.</summary>
    ServerError,
    /// <summary>Estado inesperado o cuerpo que no cumple el contrato.</summary>
    InvalidResponse,
    /// <summary>
    /// 404. Solo es un «no existe» de la API si trae un <c>code</c> conocido (p. ej. <see cref="ApiErrorCodes.RequestNotFound"/>);
    /// sin él puede venir de la plataforma o de un servidor sin ese endpoint.
    /// </summary>
    NotFound
}

/// <summary>Códigos (<c>code</c>) que devuelve la API en sus errores.</summary>
public static class ApiErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string EmailTaken = "email_taken";
    public const string InvalidCredentials = "invalid_credentials";
    public const string LockedOut = "locked_out";
    public const string InvalidRefreshToken = "invalid_refresh_token";
    /// <summary>401 de los endpoints autenticados (token de acceso no válido o cuenta inexistente).</summary>
    public const string Unauthorized = "unauthorized";

    // Recuperación de la contraseña y confirmación del correo (etapa 2). El código erróneo es InvalidCode.
    /// <summary>409 en <c>POST /me/email-confirmation</c>: el correo ya estaba confirmado.</summary>
    public const string EmailAlreadyConfirmed = "email_already_confirmed";

    // Invitaciones y amistades (tramo B).
    /// <summary>404 al canjear: el código no existe, caducó o se revocó.</summary>
    public const string InvitationInvalid = "invitation_invalid";
    /// <summary>409 al canjear el código propio.</summary>
    public const string OwnInvitation = "own_invitation";
    public const string AlreadyFriends = "already_friends";
    public const string RequestAlreadyPending = "request_already_pending";
    public const string FriendLimitReached = "friend_limit_reached";
    public const string RequestLimitReached = "request_limit_reached";
    /// <summary>404 al aceptar, rechazar o cancelar una solicitud que ya no existe.</summary>
    public const string RequestNotFound = "request_not_found";

    // Bloqueos, reportes, privacidad y eliminación de cuenta (tramo C).
    /// <summary>400 en <c>POST /me/delete</c>: la contraseña no es correcta (cuenta como intento fallido).</summary>
    public const string InvalidPassword = "invalid_password";
    /// <summary>404 al bloquear o reportar una cuenta sin relación actual, inexistente o la propia.</summary>
    public const string AccountNotFound = "account_not_found";
    /// <summary>409 al canjear: el dueño del código bloqueó a quien canjea.</summary>
    public const string BlockedByAccount = "blocked_by_account";
    /// <summary>409 al canjear: quien canjea bloqueó al dueño del código.</summary>
    public const string AccountBlocked = "account_blocked";
    /// <summary>409 al canjear: el dueño del código no acepta solicitudes nuevas.</summary>
    public const string RequestsClosed = "requests_closed";
    /// <summary>409 al bloquear: se alcanzó el máximo de bloqueos.</summary>
    public const string BlockLimitReached = "block_limit_reached";
    /// <summary>Límite de reportes (si el servidor lo usa con 409; con 429 se trata como límite de peticiones).</summary>
    public const string ReportLimitReached = "report_limit_reached";

    // Publicaciones, vitrina, actividad y reacciones (etapa 3).
    /// <summary>404 de un recurso inexistente, ajeno o no visible (perfil, publicación).</summary>
    public const string NotFound = "not_found";
    /// <summary>409 en <c>POST /me/posts</c>: el <c>id</c> pertenece a otra cuenta.</summary>
    public const string Conflict = "conflict";
    /// <summary>409 en <c>POST /me/posts</c>: la cuenta alcanzó el máximo de publicaciones.</summary>
    public const string PostLimit = "post_limit";
    /// <summary>400: el logro no es del catálogo del servidor.</summary>
    public const string InvalidAchievement = "invalid_achievement";
    /// <summary>400 en <c>PUT /me/showcase</c>: algún logro no tiene publicación del autor.</summary>
    public const string NotShared = "not_shared";
    /// <summary>400 en <c>GET /feed</c>: cursor no válido.</summary>
    public const string InvalidCursor = "invalid_cursor";
    /// <summary>400 al reaccionar a una publicación propia.</summary>
    public const string OwnPost = "own_post";
    /// <summary>400: tipo de reacción desconocido.</summary>
    public const string InvalidReaction = "invalid_reaction";

    // Retos cooperativos (etapa 4). Un reto ajeno o inexistente responde 404 not_found.
    /// <summary>400 al crear: la zona horaria IANA no es válida en el servidor.</summary>
    public const string InvalidTimeZone = "invalid_time_zone";
    /// <summary>400 al crear o invitar: algún invitado no es una amistad actual sin bloqueo.</summary>
    public const string NotFriends = "not_friends";
    /// <summary>409: la cuenta ya tiene el máximo de retos no terminados.</summary>
    public const string ChallengeLimit = "challenge_limit";
    /// <summary>409: el reto alcanzaría el máximo de participantes (invitaciones pendientes incluidas).</summary>
    public const string ParticipantLimit = "participant_limit";
    /// <summary>403: la operación es solo del organizador.</summary>
    public const string Forbidden = "forbidden";
    /// <summary>409: el reto ya empezó (invitar, retirar, aceptar o cambiar la meta).</summary>
    public const string ChallengeStarted = "challenge_started";
    /// <summary>409 al abandonar: el reto ya terminó.</summary>
    public const string ChallengeEnded = "challenge_ended";
    /// <summary>409 al enviar contribuciones fuera de la ventana de envío (o sin participar activamente).</summary>
    public const string SubmissionClosed = "submission_closed";
    /// <summary>409 al enviar contribuciones antes del inicio del reto.</summary>
    public const string ChallengeNotStarted = "challenge_not_started";

    // Salas de estudio (etapa 5). Una sala en la que no se está (o de la que se fue expulsado) responde 404 not_found.
    /// <summary>
    /// 404 al unirse a una sala: el código no existe, caducó, se regeneró o la sala terminó. 400 al recuperar la
    /// contraseña o confirmar el correo: el código no es correcto, caducó o se agotó (o el correo no tiene cuenta).
    /// </summary>
    public const string InvalidCode = "invalid_code";
    /// <summary>409 al unirse: la sala ya tiene el máximo de participantes.</summary>
    public const string RoomFull = "room_full";
    /// <summary>409 al crear o unirse: la cuenta ya tiene otra sala abierta.</summary>
    public const string RoomLimit = "room_limit";
    /// <summary>409 al unirse: la cuenta fue expulsada de esa sala.</summary>
    public const string Removed = "removed";
    /// <summary>409: la acción no vale en el estado actual de la sala.</summary>
    public const string InvalidState = "invalid_state";
    /// <summary>409 al iniciar: hacen falta al menos 2 participantes dentro.</summary>
    public const string NotEnoughParticipants = "not_enough_participants";
}

/// <summary>Error tipado de <see cref="Conexion"/>. El mensaje nunca incluye emails, contraseñas ni tokens.</summary>
public sealed class ApiException(
    ApiErrorKind kind,
    string message,
    int? statusCode = null,
    string? code = null,
    IReadOnlyDictionary<string, string[]>? fieldErrors = null,
    TimeSpan? retryAfter = null,
    Exception? innerException = null) : Exception(message, innerException)
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    public ApiErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;
    /// <summary>Extensión <c>code</c> del <c>problem+json</c> (snake_case), si la hay.</summary>
    public string? Code { get; } = code;
    /// <summary>Errores por campo tal como los envía el servidor (clave sin normalizar).</summary>
    public IReadOnlyDictionary<string, string[]> FieldErrors { get; } = fieldErrors ?? NoErrors;
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>
    /// true solo si la API respondió 401 con exactamente ese <c>code</c>: un rechazo explícito de nuestro servidor.
    /// Un 401/403 sin <c>code</c>, con cuerpo no JSON o con otro <c>code</c> no cuenta.
    /// </summary>
    public bool IsRejectedWith(string code) =>
        Kind == ApiErrorKind.Unauthorized && StatusCode == 401 && string.Equals(Code, code, StringComparison.Ordinal);

    /// <summary>true si el error es de la categoría indicada y trae exactamente ese <c>code</c> de la API.</summary>
    public bool Is(ApiErrorKind kind, string code) => Kind == kind && string.Equals(Code, code, StringComparison.Ordinal);
}
