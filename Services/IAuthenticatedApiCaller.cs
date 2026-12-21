using StudyFlow.Data;

namespace StudyFlow.Services;

/// <summary>
/// Llamadas autenticadas a la API con la sesión de cuenta del dispositivo, para los servicios que usan la cuenta
/// (amistades y siguientes). La implementa <see cref="AccountService"/>; es una interfaz aparte de
/// <see cref="IAccountService"/> para no ampliar la de la pantalla «Cuenta».
/// </summary>
public interface IAuthenticatedApiCaller
{
    /// <summary>
    /// Cuenta de la sesión vigente en memoria, o null si no hay sesión (o aún no se ha leído del almacén). Sirve para
    /// comprobar, antes de aplicar una respuesta, que la cuenta con la que se hizo la llamada sigue siendo la vigente.
    /// </summary>
    Guid? CurrentAccountId { get; }

    /// <summary>
    /// Se lanza después de cerrar sesión, de eliminar la cuenta, de que el servidor dé la sesión por caducada o de entrar con otra cuenta (no al
    /// renovar el token ni al cambiar el nombre). Puede llegar desde cualquier hilo; consulta <see cref="CurrentAccountId"/>
    /// para saber la cuenta nueva. Quien se suscribe debe desuscribirse. <see cref="AccountService"/> envía un
    /// <see cref="AccountChangedEventArgs"/> con el motivo; otros emisores pueden enviar <see cref="EventArgs.Empty"/>
    /// (motivo desconocido).
    /// </summary>
    event EventHandler? AccountChanged;

    /// <summary>
    /// Ejecuta <paramref name="call"/> con el token de acceso vigente (renovándolo si caduca pronto). Si el servidor lo
    /// rechaza de forma explícita (401 <c>unauthorized</c>) renueva una vez y reintenta; un segundo rechazo cierra la
    /// sesión local. No lanza por fallos de red, servidor o almacenamiento (van en el resultado); solo
    /// <see cref="OperationCanceledException"/> si se cancela.
    /// </summary>
    Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Func<string, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Como <see cref="CallAuthenticatedAsync{T}(Func{string, CancellationToken, Task{T}}, CancellationToken)"/>, pero solo
    /// ejecuta <paramref name="call"/> con un token de <paramref name="expectedAccountId"/>. Si el token vigente (también
    /// el que se obtiene al renovar tras un 401) es de otra cuenta, devuelve
    /// <see cref="AuthenticatedCallResult{T}.IsAccountMismatch"/> sin llamar. Para operaciones ligadas a una cuenta
    /// concreta (la cola social, reaccionar desde una actividad cargada con otra cuenta…).
    /// </summary>
    Task<AuthenticatedCallResult<T>> CallAuthenticatedAsync<T>(Guid expectedAccountId,
        Func<string, CancellationToken, Task<T>> call, CancellationToken cancellationToken = default);
}

/// <summary>Motivo de <see cref="IAuthenticatedApiCaller.AccountChanged"/>.</summary>
public enum AccountChangeReason
{
    /// <summary>Se entró (o se registró) con una cuenta distinta de la vigente.</summary>
    SignedIn,
    /// <summary>El usuario cerró sesión.</summary>
    SignedOut,
    /// <summary>La cuenta se eliminó en el servidor.</summary>
    AccountDeleted,
    /// <summary>
    /// El servidor dio la sesión por caducada o la revocó al cambiar la contraseña con un código (la cuenta sigue
    /// existiendo).
    /// </summary>
    SessionExpired
}

/// <summary>Datos de <see cref="IAuthenticatedApiCaller.AccountChanged"/> cuando el emisor conoce el motivo.</summary>
public sealed class AccountChangedEventArgs(AccountChangeReason reason) : EventArgs
{
    public AccountChangeReason Reason { get; } = reason;
}

/// <summary>
/// Resultado de <see cref="IAuthenticatedApiCaller.CallAuthenticatedAsync{T}(Func{string, CancellationToken, Task{T}}, CancellationToken)"/>.
/// Exactamente uno de estos casos: éxito (<see cref="Value"/>), sin token utilizable (<see cref="SessionFailure"/>),
/// error de la API en la propia llamada (<see cref="ApiError"/>) o, solo con la sobrecarga de cuenta esperada, token de
/// otra cuenta (<see cref="IsAccountMismatch"/>; no se llamó).
/// </summary>
public sealed class AuthenticatedCallResult<T>
{
    private AuthenticatedCallResult(Guid? accountId, T? value, AccountResultStatus? sessionFailure, ApiException? apiError,
        bool accountMismatch = false)
    {
        AccountId = accountId;
        Value = value;
        SessionFailure = sessionFailure;
        ApiError = apiError;
        IsAccountMismatch = accountMismatch;
    }

    public bool IsSuccess => SessionFailure is null && ApiError is null && !IsAccountMismatch;

    /// <summary>
    /// El token vigente era de una cuenta distinta de la esperada: la llamada no se hizo. <see cref="AccountId"/> es la
    /// cuenta del token encontrado.
    /// </summary>
    public bool IsAccountMismatch { get; }

    /// <summary>Cuenta cuyo token se usó en el último intento; null si no llegó a haber token.</summary>
    public Guid? AccountId { get; }

    public T? Value { get; }

    /// <summary>
    /// Por qué no hubo token o la sesión se perdió: <see cref="AccountResultStatus.NotSignedIn"/>,
    /// <see cref="AccountResultStatus.SessionExpired"/>, <see cref="AccountResultStatus.StorageFailed"/> o el fallo de la
    /// renovación (<see cref="AccountResultStatus.NoNetwork"/>, <see cref="AccountResultStatus.ServerNotConfigured"/>,
    /// <see cref="AccountResultStatus.ServerUnavailable"/>, <see cref="AccountResultStatus.TooManyRequests"/>…).
    /// </summary>
    public AccountResultStatus? SessionFailure { get; }

    /// <summary>Error de la llamada (cualquiera salvo el 401 <c>unauthorized</c>, que se gestiona aquí).</summary>
    public ApiException? ApiError { get; }

    public static AuthenticatedCallResult<T> Success(Guid accountId, T value) => new(accountId, value, null, null);

    public static AuthenticatedCallResult<T> FromSessionFailure(AccountResultStatus status, Guid? accountId = null)
    {
        if (status == AccountResultStatus.Success) throw new ArgumentOutOfRangeException(nameof(status));
        return new(accountId, default, status, null);
    }

    public static AuthenticatedCallResult<T> FromApiError(Guid accountId, ApiException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(accountId, default, null, error);
    }

    /// <summary>El token era de <paramref name="actualAccountId"/>, no de la cuenta esperada; no se llamó.</summary>
    public static AuthenticatedCallResult<T> FromAccountMismatch(Guid actualAccountId) =>
        new(actualAccountId, default, null, null, accountMismatch: true);

    public override string ToString() =>
        $"{nameof(AuthenticatedCallResult<T>)} {{ SessionFailure = {SessionFailure}, ApiError = {ApiError?.Kind}, AccountMismatch = {IsAccountMismatch} }}";
}
