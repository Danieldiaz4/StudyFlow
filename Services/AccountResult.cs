using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>Resultado de una operación de cuenta. El ViewModel decide el mensaje según <see cref="AccountResult.Status"/>.</summary>
public enum AccountResultStatus
{
    Success,
    /// <summary>Datos no válidos (validación local o del servidor); ver <see cref="AccountResult.FieldErrors"/>.</summary>
    ValidationFailed,
    EmailTaken,
    InvalidCredentials,
    LockedOut,
    /// <summary>
    /// Este dispositivo estaba vinculado a otra cuenta y hace falta confirmación. Alta: volver a llamar con
    /// <c>confirmAccountSwitch: true</c>. Acceso: <see cref="AccountResult.PendingSwitch"/> para confirmar o cancelar.
    /// </summary>
    AccountSwitchRequired,
    /// <summary>El cambio pendiente ya no es válido (caducó, se canceló o se sustituyó): repetir el acceso.</summary>
    AccountSwitchExpired,
    NotSignedIn,
    /// <summary>El servidor rechazó la sesión; ya se ha borrado en local.</summary>
    SessionExpired,
    NoNetwork,
    ServerNotConfigured,
    /// <summary>
    /// Servidor caído, tiempo agotado, error 5xx, respuesta fuera de contrato o 401/403 sin el <c>code</c> de un rechazo
    /// explícito de la API (p. ej. la plataforma de hospedaje con el servidor parado). La sesión se conserva.
    /// </summary>
    ServerUnavailable,
    /// <summary>Límite de peticiones; ver <see cref="AccountResult.RetryAfter"/>.</summary>
    TooManyRequests,
    /// <summary>La cuenta es válida pero no se pudo guardar la sesión en el almacenamiento seguro.</summary>
    StorageFailed,
    /// <summary>
    /// Al eliminar la cuenta: la contraseña no es correcta (400 <c>invalid_password</c>). Cuenta como intento fallido:
    /// tras varios, el servidor responde <see cref="LockedOut"/>.
    /// </summary>
    InvalidPassword,
    /// <summary>
    /// Recuperación de la contraseña o confirmación del correo: el código no es correcto, caducó o se agotaron sus
    /// intentos (400 <c>invalid_code</c>). En la recuperación también cubre un correo sin cuenta. Hay que pedir otro.
    /// </summary>
    InvalidCode
}

public sealed record AccountResult
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoErrors =
        new Dictionary<string, IReadOnlyList<string>>();

    public required AccountResultStatus Status { get; init; }
    public bool IsSuccess => Status == AccountResultStatus.Success;
    /// <summary>Cuenta resultante cuando <see cref="IsSuccess"/>.</summary>
    public AccountInfo? Account { get; init; }
    /// <summary>Mensajes por campo (<see cref="AccountFields"/>; otras claves si el servidor las envía).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors { get; init; } = NoErrors;
    /// <summary>Solo en acceso con <see cref="AccountResultStatus.AccountSwitchRequired"/>.</summary>
    public PendingAccountSwitch? PendingSwitch { get; init; }
    public TimeSpan? RetryAfter { get; init; }

    public static AccountResult Success(AccountInfo account) => new() { Status = AccountResultStatus.Success, Account = account };

    public static AccountResult Failure(AccountResultStatus status) => new() { Status = status };
}

/// <summary>Token de acceso válido o el motivo por el que no lo hay. No muestra el token en <see cref="ToString"/>.</summary>
public sealed record AccessTokenResult(AccountResultStatus Status, string? AccessToken)
{
    public bool IsSuccess => Status == AccountResultStatus.Success && AccessToken is not null;

    /// <summary>Cuenta a la que pertenece <see cref="AccessToken"/> (cuando hay token).</summary>
    public Guid? AccountId { get; init; }

    public override string ToString() => $"{nameof(AccessTokenResult)} {{ Status = {Status} }}";
}

/// <summary>
/// Acceso correcto a una cuenta distinta de la última vinculada, retenido solo en memoria hasta que el usuario
/// confirme o cancele. Caduca en <see cref="ExpiresAtUtc"/>; los tokens no son accesibles desde fuera.
/// </summary>
public sealed class PendingAccountSwitch
{
    internal PendingAccountSwitch(AuthResponse response, DateTimeOffset expiresAtUtc)
    {
        Response = response;
        ExpiresAtUtc = expiresAtUtc;
    }

    /// <summary>Cuenta en la que se va a entrar (para el texto del diálogo).</summary>
    public AccountInfo Account => new(Response.AccountId, Response.Email, Response.DisplayName, Response.EmailConfirmed);
    public DateTimeOffset ExpiresAtUtc { get; }
    internal AuthResponse Response { get; }

    public override string ToString() => nameof(PendingAccountSwitch);
}
