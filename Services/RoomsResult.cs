using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>Resultado de una operación de salas. El ViewModel decide el mensaje según <see cref="RoomsResult.Status"/>.</summary>
public enum RoomsResultStatus
{
    Success,
    /// <summary>
    /// Datos no válidos: plan, código u objetivo (validación local) o 400 <c>validation_failed</c> (p. ej. expulsarse a sí
    /// mismo); ver <see cref="RoomsResult.FieldErrors"/> (claves de <see cref="RoomFields"/>).
    /// </summary>
    ValidationFailed,
    NotSignedIn,
    /// <summary>El servidor rechazó la sesión; ya se ha cerrado en local.</summary>
    SessionExpired,
    /// <summary>No se pudo leer la sesión del almacenamiento seguro.</summary>
    StorageFailed,
    /// <summary>La cuenta cambió mientras la llamada estaba en curso: su respuesta se descartó.</summary>
    AccountChanged,
    NoNetwork,
    ServerNotConfigured,
    /// <summary>Servidor caído, tiempo agotado, 5xx, respuesta fuera de contrato o 401/403/404 sin un <c>code</c> conocido.</summary>
    ServerUnavailable,
    /// <summary>429 (crear, unirse y regenerar el código tienen un límite propio); ver <see cref="RoomsResult.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>
    /// 404 <c>not_found</c>: la sala no existe o ya no es visible (p. ej. expulsión). Si era la sala en curso, ya se ha
    /// finalizado (<see cref="RoomsResult.Finished"/>). Texto sugerido: «Esta sala ya no está disponible».
    /// </summary>
    NotFound,
    /// <summary>404 <c>invalid_code</c> al unirse: código inexistente, caducado, regenerado o sala terminada.</summary>
    InvalidCode,
    /// <summary>403 <c>not_friends</c> al unirse: no es una amistad actual del organizador.</summary>
    NotFriends,
    /// <summary>403 <c>forbidden</c>: la acción es solo del organizador.</summary>
    Forbidden,
    /// <summary>409 <c>room_full</c>.</summary>
    RoomFull,
    /// <summary>409 <c>room_limit</c>: la cuenta ya tiene otra sala abierta.</summary>
    RoomLimit,
    /// <summary>409 <c>removed</c>: la cuenta fue expulsada de esa sala.</summary>
    Removed,
    /// <summary>409 <c>account_blocked</c>: esta cuenta bloqueó a alguien de la sala.</summary>
    AccountBlocked,
    /// <summary>409 <c>blocked_by_account</c>: alguien de la sala bloqueó a esta cuenta.</summary>
    BlockedByAccount,
    /// <summary>409 <c>invalid_state</c>: la acción no vale en el estado actual de la sala.</summary>
    InvalidState,
    /// <summary>409 <c>not_enough_participants</c> al iniciar: hacen falta al menos 2 dentro.</summary>
    NotEnoughParticipants,
    /// <summary>
    /// Hay una sesión de estudio local iniciada: no se llamó a la API. La UI ofrece ir a la sesión para terminarla o descartarla.
    /// </summary>
    LocalSessionActive,
    /// <summary>Ya se sigue otra sala en este dispositivo: no se llamó a la API.</summary>
    AlreadyInRoom,
    /// <summary>El objetivo elegido no existe o no está activo (campo <see cref="RoomFields.GoalId"/>).</summary>
    GoalNotAvailable,
    /// <summary>
    /// Fallo de la base de datos local al guardar o cerrar la sala. Si el servidor ya confirmó la acción, su estado sí se aplicó
    /// en memoria; el cierre se reintentará en la siguiente consulta o al volver a abrir la app.
    /// </summary>
    LocalStorageFailed
}

/// <summary>Resultado sin datos.</summary>
public record RoomsResult
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoErrors =
        new Dictionary<string, IReadOnlyList<string>>();

    public required RoomsResultStatus Status { get; init; }
    public bool IsSuccess => Status == RoomsResultStatus.Success;
    public TimeSpan? RetryAfter { get; init; }
    /// <summary>Mensajes por campo (<see cref="RoomFields"/>; otras claves si el servidor las envía).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; init; } = NoErrors;

    /// <summary>
    /// Si esta operación cerró la participación local (salir, sala terminada, 404…), el resumen de lo estudiado; si no, null.
    /// También queda en <see cref="IRoomsService.LastFinished"/>.
    /// </summary>
    public RoomFinishSummary? Finished { get; init; }

    public static RoomsResult Ok() => new() { Status = RoomsResultStatus.Success };

    public static RoomsResult Failure(RoomsResultStatus status) => new() { Status = status };
}

/// <summary>Resultado con datos.</summary>
public sealed record RoomsResult<T> : RoomsResult
{
    /// <summary>Con éxito, el valor (puede ser null si la operación lo permite, p. ej. sin sala abierta). En un fallo, null.</summary>
    public T? Value { get; init; }

    public static RoomsResult<T> Ok(T? value, RoomFinishSummary? finished = null) =>
        new() { Status = RoomsResultStatus.Success, Value = value, Finished = finished };

    /// <summary>Copia un fallo.</summary>
    public static RoomsResult<T> From(RoomsResult failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new()
        {
            Status = failure.Status, RetryAfter = failure.RetryAfter, FieldErrors = failure.FieldErrors, Finished = failure.Finished
        };
    }
}
