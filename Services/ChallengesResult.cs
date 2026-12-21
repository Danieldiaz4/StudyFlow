namespace StudyFlow.Services;

/// <summary>Resultado de una operación de retos. El ViewModel decide el mensaje según <see cref="ChallengesResult.Status"/>.</summary>
public enum ChallengesResultStatus
{
    Success,
    /// <summary>
    /// Datos no válidos: validación local (<see cref="Models.ChallengeRules"/>) o 400 <c>validation_failed</c>; ver
    /// <see cref="ChallengesResult.FieldErrors"/> (claves de <see cref="Models.ChallengeFields"/>).
    /// </summary>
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
    /// <summary>Límite de peticiones (429; crear e invitar tienen un límite propio); ver <see cref="ChallengesResult.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>
    /// 404 <c>not_found</c>: el reto no existe o ya no es visible para esta cuenta. Ya se ha quitado de la caché.
    /// Texto sugerido: «Este reto ya no está disponible».
    /// </summary>
    NotFound,
    /// <summary>
    /// 400 <c>invalid_time_zone</c>, o la zona del dispositivo no tiene identificador IANA (no se llegó a llamar).
    /// Texto sugerido: «No se pudo determinar la zona horaria del dispositivo».
    /// </summary>
    InvalidTimeZone,
    /// <summary>400 <c>not_friends</c>: algún invitado ya no es una amistad actual o hay un bloqueo.</summary>
    NotFriends,
    /// <summary>409 <c>challenge_limit</c>: la cuenta ya tiene el máximo de retos no terminados (<see cref="Models.ChallengeRules.MaxUnfinishedChallenges"/>).</summary>
    ChallengeLimit,
    /// <summary>409 <c>participant_limit</c>: el reto alcanzaría el máximo de participantes (<see cref="Models.ChallengeRules.MaxParticipants"/>).</summary>
    ParticipantLimit,
    /// <summary>403 <c>forbidden</c>: la operación es solo del organizador.</summary>
    Forbidden,
    /// <summary>409 <c>challenge_started</c>: el reto ya empezó (invitar, retirar invitación, aceptar o cambiar la meta).</summary>
    ChallengeStarted,
    /// <summary>409 <c>challenge_ended</c>: el reto ya terminó (abandonar).</summary>
    ChallengeEnded,
    /// <summary>409 <c>account_blocked</c> al aceptar: esta cuenta bloqueó al organizador.</summary>
    AccountBlocked,
    /// <summary>409 <c>blocked_by_account</c> al aceptar: el organizador bloqueó a esta cuenta.</summary>
    BlockedByAccount,
    /// <summary>409 <c>submission_closed</c> al enviar contribuciones: fuera de la ventana de envío o sin participar.</summary>
    SubmissionClosed,
    /// <summary>409 <c>challenge_not_started</c> al enviar contribuciones antes del inicio (reloj del dispositivo adelantado).</summary>
    ChallengeNotStarted
}

/// <summary>Resultado sin datos (rechazar, sincronizar).</summary>
public record ChallengesResult
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoErrors =
        new Dictionary<string, IReadOnlyList<string>>();

    public required ChallengesResultStatus Status { get; init; }
    public bool IsSuccess => Status == ChallengesResultStatus.Success;
    public TimeSpan? RetryAfter { get; init; }
    /// <summary>Mensajes por campo (<see cref="Models.ChallengeFields"/>; otras claves si el servidor las envía).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; init; } = NoErrors;

    public static ChallengesResult Ok() => new() { Status = ChallengesResultStatus.Success };

    public static ChallengesResult Failure(ChallengesResultStatus status) => new() { Status = status };
}

/// <summary>Resultado con datos.</summary>
public sealed record ChallengesResult<T> : ChallengesResult
{
    /// <summary>
    /// Con éxito, siempre presente. En un fallo de consulta (lista o detalle), la última copia conocida en memoria de esta
    /// cuenta si la hay (con <c>IsFromCache = true</c>); null en el resto.
    /// </summary>
    public T? Value { get; init; }

    public static ChallengesResult<T> Ok(T value) => new() { Status = ChallengesResultStatus.Success, Value = value };

    /// <summary>Copia un fallo, opcionalmente con el último valor conocido.</summary>
    public static ChallengesResult<T> From(ChallengesResult failure, T? lastKnown = default)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new()
        {
            Status = failure.Status, RetryAfter = failure.RetryAfter, FieldErrors = failure.FieldErrors, Value = lastKnown
        };
    }
}
