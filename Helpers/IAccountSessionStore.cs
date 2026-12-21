using StudyFlow.Models;

namespace StudyFlow.Helpers;

/// <summary>
/// Persistencia local de la sesión de cuenta, fuera de SQLite. Ningún método lanza excepciones por fallos del
/// almacenamiento: se registran y se devuelve un estado («sin sesión», «no se pudo leer») o <c>false</c>.
/// </summary>
public interface IAccountSessionStore
{
    /// <summary>
    /// Lee la sesión guardada. <see cref="AccountSessionLoadStatus.NoSession"/> si no hay, se cerró sesión o está corrupta
    /// o incompleta (en esos dos últimos casos se borra); <see cref="AccountSessionLoadStatus.ReadFailed"/> si el
    /// almacenamiento falló al leer (puede ser transitorio: no se borra nada y conviene reintentar).
    /// </summary>
    Task<AccountSessionLoadResult> LoadAsync();

    /// <summary>Guarda la sesión sustituyendo la anterior. <c>false</c> si el almacenamiento seguro falla.</summary>
    Task<bool> SaveAsync(AccountSession session);

    /// <summary>
    /// Borra la sesión guardada; aunque el borrado falle, no vuelve a cargarse hasta guardar otra.
    /// No toca <see cref="GetLastLinkedAccountId"/>.
    /// </summary>
    Task ClearAsync();

    /// <summary>Última cuenta vinculada a este dispositivo; se conserva tras cerrar sesión.</summary>
    Guid? GetLastLinkedAccountId();

    void SetLastLinkedAccountId(Guid accountId);

    /// <summary>
    /// Olvida la última cuenta vinculada (tras eliminarla): el siguiente acceso con cualquier cuenta no pide confirmar el
    /// cambio de cuenta. No toca la sesión guardada.
    /// </summary>
    void ForgetLastLinkedAccountId();
}

/// <summary>Resultado de <see cref="IAccountSessionStore.LoadAsync"/>.</summary>
public enum AccountSessionLoadStatus
{
    /// <summary>No hay sesión válida guardada.</summary>
    NoSession,

    /// <summary>Hay sesión: <see cref="AccountSessionLoadResult.Session"/> no es null.</summary>
    Loaded,

    /// <summary>No se pudo leer el almacenamiento; el contenido guardado (si lo hay) se conserva.</summary>
    ReadFailed
}

/// <summary>Estado de la lectura y, si es <see cref="AccountSessionLoadStatus.Loaded"/>, la sesión.</summary>
public readonly record struct AccountSessionLoadResult(AccountSessionLoadStatus Status, AccountSession? Session)
{
    public static AccountSessionLoadResult NoSession => new(AccountSessionLoadStatus.NoSession, null);

    public static AccountSessionLoadResult ReadFailed => new(AccountSessionLoadStatus.ReadFailed, null);

    public static AccountSessionLoadResult Loaded(AccountSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(AccountSessionLoadStatus.Loaded, session);
    }
}
