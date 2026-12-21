namespace StudyFlow.Services;

/// <summary>
/// Trabajo de mejor esfuerzo que <see cref="AccountService"/> espera (con un tiempo máximo corto) justo antes de cerrar la
/// sesión de <c>accountId</c> o de sustituirla por otra cuenta, mientras su token aún vale. Ej.: salir de la sala de
/// estudio en el servidor. No debe lanzar salvo <see cref="OperationCanceledException"/>; un fallo nunca impide el cierre.
/// </summary>
public interface IAccountSignOutHook
{
    Task BeforeSignOutAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// La sesión de <c>accountId</c> ya la revocó el servidor (p. ej. al cambiar la contraseña con un código) y se va a
    /// cerrar en local: sus tokens ya no valen, así que no se llama a la API. Ej.: dejar la salida de la sala pendiente para
    /// cuando esa cuenta vuelva a entrar. No debe lanzar salvo <see cref="OperationCanceledException"/>.
    /// </summary>
    Task OnSessionRevokedAsync(Guid accountId, CancellationToken cancellationToken);
}
