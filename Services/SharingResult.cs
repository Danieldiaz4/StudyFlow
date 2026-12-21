namespace StudyFlow.Services;

/// <summary>Resultado de una operación de compartir. El ViewModel decide el mensaje según <see cref="SharingResult.Status"/>.</summary>
public enum SharingResultStatus
{
    Success,
    /// <summary>Datos no válidos (validación local o 400 del servidor sin un <c>code</c> más concreto).</summary>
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
    /// <summary>Límite de peticiones; ver <see cref="SharingResult.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>
    /// El perfil o la publicación no existe o ya no es visible (404 <c>not_found</c>: sin amistad, con bloqueo o retirada).
    /// Texto sugerido para el perfil: «Este perfil ya no está disponible». Ya se ha quitado de la caché.
    /// </summary>
    NotFound,
    /// <summary>Se intentó reaccionar a una publicación propia (400 <c>own_post</c>).</summary>
    OwnPost,
    /// <summary>El cursor de la actividad ya no vale (400 <c>invalid_cursor</c>): hay que recargar desde el principio.</summary>
    InvalidCursor,
    /// <summary>El logro no está desbloqueado en este dispositivo o no es del catálogo.</summary>
    NotUnlocked,
    /// <summary>Algún logro de la vitrina no tiene publicación confirmada (400 <c>not_shared</c>).</summary>
    NotShared
}

/// <summary>Resultado sin datos (compartir, retirar).</summary>
public record SharingResult
{
    public required SharingResultStatus Status { get; init; }
    public bool IsSuccess => Status == SharingResultStatus.Success;
    public TimeSpan? RetryAfter { get; init; }

    public static SharingResult Ok() => new() { Status = SharingResultStatus.Success };

    public static SharingResult Failure(SharingResultStatus status) => new() { Status = status };
}

/// <summary>Resultado con datos.</summary>
public sealed record SharingResult<T> : SharingResult
{
    /// <summary>
    /// Con éxito, siempre presente. En un fallo de consulta (estado propio, actividad, perfil), la última copia conocida
    /// en memoria de esta cuenta si la hay (con <c>IsFromCache</c> o <c>IsServerStateKnown = false</c>); null en el resto.
    /// </summary>
    public T? Value { get; init; }

    public static SharingResult<T> Ok(T value) => new() { Status = SharingResultStatus.Success, Value = value };

    /// <summary>Copia un fallo, opcionalmente con el último valor conocido.</summary>
    public static SharingResult<T> From(SharingResult failure, T? lastKnown = default)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new() { Status = failure.Status, RetryAfter = failure.RetryAfter, Value = lastKnown };
    }
}
