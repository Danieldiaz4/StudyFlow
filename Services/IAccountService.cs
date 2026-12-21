using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Cuenta opcional del dispositivo. Nunca toca SQLite ni el historial local. No lanza excepciones por fallos de red,
/// servidor o almacenamiento (van en el resultado); solo <see cref="OperationCanceledException"/> si se cancela.
/// </summary>
public interface IAccountService
{
    /// <summary>Cuenta con la que se ha entrado o null. Sin red: lee el almacén una vez y lo memoriza.</summary>
    Task<AccountInfo?> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea la cuenta y entra. Si el dispositivo estuvo vinculado a otra cuenta y <paramref name="confirmAccountSwitch"/>
    /// es false, devuelve <see cref="AccountResultStatus.AccountSwitchRequired"/> sin llamar al servidor.
    /// </summary>
    Task<AccountResult> RegisterAsync(string email, string password, string displayName, bool confirmAccountSwitch = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Entra con una cuenta. Si es distinta de la última vinculada no guarda nada y devuelve
    /// <see cref="AccountResultStatus.AccountSwitchRequired"/> con <see cref="AccountResult.PendingSwitch"/>.
    /// </summary>
    Task<AccountResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Guarda la sesión de un acceso pendiente aceptado por el usuario.</summary>
    Task<AccountResult> ConfirmAccountSwitchAsync(PendingAccountSwitch pending, CancellationToken cancellationToken = default);

    /// <summary>
    /// Descarta un acceso pendiente al momento. No guarda nada; la revocación de su sesión remota (mejor esfuerzo)
    /// sigue en segundo plano y no se espera.
    /// </summary>
    Task CancelAccountSwitchAsync(PendingAccountSwitch pending);

    /// <summary>
    /// Siempre cierra la sesión local y devuelve en cuanto está cerrada, sin esperar a la red ni a una renovación en
    /// curso (que ya no podrá volver a guardarla). La revocación remota es de mejor esfuerzo y sigue en segundo plano.
    /// </summary>
    Task LogoutAsync();

    Task<AccountResult> UpdateDisplayNameAsync(string displayName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Token de acceso vigente, renovándolo si caduca en menos de un minuto (para futuros servicios de sincronización).
    /// Cancelar deja de esperar, pero una renovación ya enviada termina y guarda su resultado.
    /// </summary>
    Task<AccessTokenResult> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Elimina la cuenta vigente en el servidor de forma inmediata e irreversible (pide la contraseña).
    /// <para>
    /// Con éxito (<see cref="AccountResult.Account"/> null): cierra la sesión local, olvida la última cuenta vinculada
    /// (el siguiente acceso con otra cuenta no pide confirmar el cambio) y lanza
    /// <see cref="IAuthenticatedApiCaller.AccountChanged"/>, que vacía la caché social. Nunca toca SQLite: el historial
    /// local se conserva. Una vez enviada la petición, el cierre local no se cancela.
    /// </para>
    /// <para>
    /// Fallos: <see cref="AccountResultStatus.ValidationFailed"/> (contraseña vacía o demasiado larga, campo
    /// <see cref="AccountFields.Password"/>; sin llamar al servidor), <see cref="AccountResultStatus.InvalidPassword"/>,
    /// <see cref="AccountResultStatus.LockedOut"/> (demasiados intentos), <see cref="AccountResultStatus.TooManyRequests"/>,
    /// <see cref="AccountResultStatus.NotSignedIn"/>, <see cref="AccountResultStatus.SessionExpired"/>,
    /// <see cref="AccountResultStatus.StorageFailed"/>, <see cref="AccountResultStatus.NoNetwork"/>,
    /// <see cref="AccountResultStatus.ServerNotConfigured"/> y <see cref="AccountResultStatus.ServerUnavailable"/>. En
    /// todos ellos la cuenta y la sesión se conservan (salvo <c>SessionExpired</c>, que ya la cerró).
    /// </para>
    /// </summary>
    Task<AccountResult> DeleteAccountAsync(string password, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pide al servidor que envíe un código de recuperación a <paramref name="email"/>. No necesita sesión ni la toca.
    /// <para>
    /// Con éxito (<see cref="AccountResult.Account"/> null) no se sabe si el correo tiene cuenta: el servidor responde
    /// igual en los dos casos y, si se repite antes de 60 s, no envía otro.
    /// </para>
    /// <para>
    /// Fallos: <see cref="AccountResultStatus.ValidationFailed"/> (email vacío o mal formado, campo
    /// <see cref="AccountFields.Email"/>; sin llamar al servidor si es local), <see cref="AccountResultStatus.TooManyRequests"/>,
    /// <see cref="AccountResultStatus.NoNetwork"/>, <see cref="AccountResultStatus.ServerNotConfigured"/> y
    /// <see cref="AccountResultStatus.ServerUnavailable"/>.
    /// </para>
    /// </summary>
    Task<AccountResult> RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cambia la contraseña de la cuenta de <paramref name="email"/> con el código recibido. Con éxito <b>no entra</b>
    /// (<see cref="AccountResult.Account"/> null): hay que entrar con la contraseña nueva.
    /// <para>
    /// El servidor revoca todas las sesiones de esa cuenta: si la sesión vigente de este dispositivo es de ese mismo
    /// correo, se cierra en local y se lanza <see cref="IAuthenticatedApiCaller.AccountChanged"/> con
    /// <see cref="AccountChangeReason.SessionExpired"/> (la cuenta sigue existiendo). La sesión de otra cuenta no se toca.
    /// Una vez enviada la petición, el cierre local no se cancela.
    /// </para>
    /// <para>
    /// Fallos: <see cref="AccountResultStatus.ValidationFailed"/> (campos <see cref="AccountFields.Email"/>,
    /// <see cref="AccountFields.Code"/> y <see cref="AccountFields.NewPassword"/>, con las reglas del alta; sin llamar al
    /// servidor si es local), <see cref="AccountResultStatus.InvalidCode"/> (código erróneo, caducado o agotado, o correo
    /// sin cuenta), <see cref="AccountResultStatus.TooManyRequests"/>, <see cref="AccountResultStatus.NoNetwork"/>,
    /// <see cref="AccountResultStatus.ServerNotConfigured"/> y <see cref="AccountResultStatus.ServerUnavailable"/>. En
    /// todos ellos la contraseña y la sesión local se conservan.
    /// </para>
    /// </summary>
    Task<AccountResult> ResetPasswordAsync(string email, string code, string newPassword,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Pide un código de confirmación para el correo de la cuenta vigente.
    /// <para>
    /// Con éxito devuelve la cuenta actual en <see cref="AccountResult.Account"/>. Si el servidor dice que el correo ya
    /// estaba confirmado (409 <c>email_already_confirmed</c>) también es éxito: la sesión guardada pasa a
    /// <see cref="AccountInfo.EmailConfirmed"/> true y no se envía ningún código.
    /// </para>
    /// <para>
    /// Fallos: <see cref="AccountResultStatus.TooManyRequests"/> (5 por hora), <see cref="AccountResultStatus.NotSignedIn"/>
    /// (sin sesión o se cerró o cambió de cuenta mientras tanto), <see cref="AccountResultStatus.SessionExpired"/>,
    /// <see cref="AccountResultStatus.StorageFailed"/>, <see cref="AccountResultStatus.NoNetwork"/>,
    /// <see cref="AccountResultStatus.ServerNotConfigured"/> y <see cref="AccountResultStatus.ServerUnavailable"/>.
    /// </para>
    /// </summary>
    Task<AccountResult> RequestEmailConfirmationAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirma el correo de la cuenta vigente con el código recibido (idempotente si ya lo estaba).
    /// <para>
    /// Con éxito actualiza la sesión guardada y en memoria (<see cref="AccountInfo.EmailConfirmed"/> true, más el email y
    /// el nombre que devuelva el servidor) y devuelve la cuenta. Si mientras tanto se cerró sesión o se cambió de cuenta,
    /// devuelve <see cref="AccountResultStatus.NotSignedIn"/> sin guardar nada.
    /// </para>
    /// <para>
    /// Fallos: <see cref="AccountResultStatus.ValidationFailed"/> (campo <see cref="AccountFields.Code"/>; sin llamar al
    /// servidor si es local), <see cref="AccountResultStatus.InvalidCode"/>, <see cref="AccountResultStatus.TooManyRequests"/>,
    /// <see cref="AccountResultStatus.NotSignedIn"/>, <see cref="AccountResultStatus.SessionExpired"/>,
    /// <see cref="AccountResultStatus.StorageFailed"/>, <see cref="AccountResultStatus.NoNetwork"/>,
    /// <see cref="AccountResultStatus.ServerNotConfigured"/> y <see cref="AccountResultStatus.ServerUnavailable"/>.
    /// </para>
    /// </summary>
    Task<AccountResult> ConfirmEmailAsync(string code, CancellationToken cancellationToken = default);
}
