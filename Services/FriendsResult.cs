namespace StudyFlow.Services;

/// <summary>Resultado de una operación de amistades. El ViewModel decide el mensaje según <see cref="FriendsResult.Status"/>.</summary>
public enum FriendsResultStatus
{
    Success,
    /// <summary>Datos no válidos (validación local o del servidor); ver <see cref="FriendsResult.FieldErrors"/>.</summary>
    ValidationFailed,
    /// <summary>No hay sesión de cuenta.</summary>
    NotSignedIn,
    /// <summary>El servidor rechazó la sesión; ya se ha cerrado en local.</summary>
    SessionExpired,
    /// <summary>No se pudo leer la sesión del almacenamiento seguro.</summary>
    StorageFailed,
    /// <summary>La cuenta cambió (o se cerró sesión) mientras la llamada estaba en curso: su respuesta se descartó.</summary>
    AccountChanged,
    NoNetwork,
    ServerNotConfigured,
    /// <summary>Servidor caído, tiempo agotado, 5xx, respuesta fuera de contrato o 401/403/404 sin un <c>code</c> conocido.</summary>
    ServerUnavailable,
    /// <summary>Límite de peticiones; ver <see cref="FriendsResult.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>El código no existe, caducó o se revocó (404 <c>invitation_invalid</c>).</summary>
    InvitationInvalid,
    /// <summary>Se intentó canjear el código propio (409 <c>own_invitation</c>).</summary>
    OwnInvitation,
    AlreadyFriends,
    RequestAlreadyPending,
    /// <summary>Alguna de las dos cuentas alcanzó el máximo de amistades.</summary>
    FriendLimitReached,
    /// <summary>Se alcanzó el máximo de solicitudes pendientes.</summary>
    RequestLimitReached,
    /// <summary>La solicitud ya no existe (otra persona la aceptó, rechazó o canceló). Ya se ha quitado de la caché.</summary>
    RequestNotFound,
    /// <summary>
    /// Al canjear: el dueño del código ha bloqueado a esta cuenta (409 <c>blocked_by_account</c>).
    /// Texto sugerido: «No puedes enviar una solicitud a esta persona.»
    /// </summary>
    BlockedByAccount,
    /// <summary>
    /// Al canjear: esta cuenta ha bloqueado al dueño del código (409 <c>account_blocked</c>).
    /// Texto sugerido: «Has bloqueado a esta persona. Desbloquéala en Privacidad.»
    /// </summary>
    AccountBlocked,
    /// <summary>
    /// Al canjear: el dueño del código no acepta solicitudes nuevas (409 <c>requests_closed</c>).
    /// Texto sugerido: «Esta persona no acepta solicitudes ahora.»
    /// </summary>
    RequestsClosed,
    /// <summary>
    /// Al bloquear o reportar: ya no hay relación con esa cuenta (amistad o solicitud pendiente; para reportar, tampoco
    /// bloqueo) o ya no existe (404 <c>account_not_found</c>). Al bloquear, su amistad y solicitudes ya se han quitado de la caché.
    /// </summary>
    AccountNotFound,
    /// <summary>Se alcanzó el máximo de cuentas bloqueadas (<see cref="Models.ReportRules.BlockLimit"/>).</summary>
    BlockLimitReached,
    /// <summary>Se alcanzó el máximo de reportes (409 <c>report_limit_reached</c>; un 429 llega como <see cref="TooManyRequests"/>).</summary>
    ReportLimitReached
}

/// <summary>Resultado sin datos (rechazar, cancelar, eliminar, revocar).</summary>
public record FriendsResult
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoErrors =
        new Dictionary<string, IReadOnlyList<string>>();

    public required FriendsResultStatus Status { get; init; }
    public bool IsSuccess => Status == FriendsResultStatus.Success;
    public TimeSpan? RetryAfter { get; init; }
    /// <summary>Mensajes por campo (<see cref="Models.FriendFields"/>; otras claves si el servidor las envía).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; init; } = NoErrors;

    public static FriendsResult Ok() => new() { Status = FriendsResultStatus.Success };

    public static FriendsResult Failure(FriendsResultStatus status) => new() { Status = status };
}

/// <summary>Resultado con datos.</summary>
public sealed record FriendsResult<T> : FriendsResult
{
    /// <summary>
    /// Con éxito, siempre presente. En un fallo, la última copia conocida en memoria de esta cuenta, si la hay y la
    /// operación es de consulta (resumen, invitación, bloqueados o privacidad); null en el resto.
    /// </summary>
    public T? Value { get; init; }

    public static FriendsResult<T> Ok(T value) => new() { Status = FriendsResultStatus.Success, Value = value };

    /// <summary>Copia un fallo, opcionalmente con el último valor conocido.</summary>
    public static FriendsResult<T> From(FriendsResult failure, T? lastKnown = default)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new()
        {
            Status = failure.Status, RetryAfter = failure.RetryAfter, FieldErrors = failure.FieldErrors, Value = lastKnown
        };
    }
}
