using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Invitaciones por código y amistades de la cuenta vigente. Requiere cuenta y servidor; el resto de la app no depende
/// de él. No lanza por fallos de red, servidor o sesión (van en el resultado); solo
/// <see cref="OperationCanceledException"/> si se cancela y <see cref="ArgumentException"/> ante un identificador vacío.
/// <para>
/// Caché solo en memoria, ligada a la cuenta: se vacía al cerrar sesión, al caducar la sesión o al cambiar de cuenta, y
/// una respuesta de una cuenta anterior nunca se guarda ni se devuelve (<see cref="FriendsResultStatus.AccountChanged"/>).
/// Tras cada cambio confirmado por el servidor la caché se actualiza: <c>GetSummaryAsync()</c> devuelve el estado nuevo
/// sin red.
/// </para>
/// </summary>
public interface IFriendsService
{
    /// <summary>
    /// Amigos y solicitudes entrantes y salientes. Sin <paramref name="forceRefresh"/>, devuelve la caché si existe
    /// (<see cref="FriendsSummary.IsFromCache"/>); si no, consulta el servidor (las dos peticiones en paralelo). Si la
    /// consulta falla, <see cref="FriendsResult{T}.Value"/> trae la caché de esta cuenta si la hay.
    /// </summary>
    Task<FriendsResult<FriendsSummary>> GetSummaryAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Estado de la invitación según el servidor. Incluye el código en claro solo si se creó en esta ejecución con esta
    /// cuenta y sigue siendo el vigente. Si la consulta falla, <see cref="FriendsResult{T}.Value"/> trae el último estado
    /// conocido de esta cuenta si lo hay.
    /// </summary>
    Task<FriendsResult<InvitationState>> GetInvitationAsync(CancellationToken cancellationToken = default);

    /// <summary>Crea un código nuevo (el anterior deja de valer) y lo conserva en memoria para volver a mostrarlo.</summary>
    Task<FriendsResult<InvitationState>> CreateInvitationAsync(CancellationToken cancellationToken = default);

    /// <summary>Revoca el código vigente y lo olvida.</summary>
    Task<FriendsResult> RevokeInvitationAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Canjea el código de otra persona y crea una solicitud pendiente. Normaliza el código
    /// (<see cref="FriendRules.NormalizeInvitationCode"/>) y lo valida en local antes de llamar al servidor
    /// (<see cref="FriendsResultStatus.ValidationFailed"/> con el campo <see cref="FriendFields.Code"/>). Además de los
    /// fallos del tramo B puede devolver <see cref="FriendsResultStatus.BlockedByAccount"/>,
    /// <see cref="FriendsResultStatus.AccountBlocked"/> y <see cref="FriendsResultStatus.RequestsClosed"/>.
    /// </summary>
    Task<FriendsResult<FriendRequestItem>> SendFriendRequestAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>Acepta una solicitud entrante. Con <see cref="FriendsResultStatus.RequestNotFound"/> también la quita de la caché.</summary>
    Task<FriendsResult<FriendItem>> AcceptFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>Rechaza una solicitud entrante. Con <see cref="FriendsResultStatus.RequestNotFound"/> también la quita de la caché.</summary>
    Task<FriendsResult> RejectFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>Cancela una solicitud enviada. Con <see cref="FriendsResultStatus.RequestNotFound"/> también la quita de la caché.</summary>
    Task<FriendsResult> CancelFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default);

    /// <summary>Elimina una amistad (idempotente en el servidor).</summary>
    Task<FriendsResult> RemoveFriendAsync(Guid friendAccountId, CancellationToken cancellationToken = default);

    // Bloqueos, reportes y privacidad (tramo C). Van en este servicio porque bloquear modifica la misma caché de amistades
    // y solicitudes, y todo comparte el aislamiento por cuenta.

    /// <summary>
    /// Cuentas bloqueadas, de la más reciente a la más antigua. Siempre consulta el servidor; si falla,
    /// <see cref="FriendsResult{T}.Value"/> trae la última lista conocida de esta cuenta si la hay.
    /// </summary>
    Task<FriendsResult<IReadOnlyList<BlockedAccountItem>>> GetBlockedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Bloquea a una cuenta con la que hay amistad o solicitud pendiente (entrante o saliente). Idempotente: si ya estaba
    /// bloqueada devuelve el bloqueo existente. Al confirmarse, quita de la caché la amistad y las solicitudes de esa cuenta
    /// y la añade a la lista de bloqueados en memoria. Ninguna de las dos cuentas podrá enviar solicitudes a la otra.
    /// Fallos propios: <see cref="FriendsResultStatus.AccountNotFound"/> (ya no hay relación; también se quita de la caché)
    /// y <see cref="FriendsResultStatus.BlockLimitReached"/>.
    /// </summary>
    /// <param name="accountId">Cuenta de la otra persona (<see cref="FriendItem.AccountId"/> o <see cref="FriendRequestItem.AccountId"/>).</param>
    Task<FriendsResult<BlockedAccountItem>> BlockAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Desbloquea (idempotente en el servidor) y la quita de la lista en memoria. No restaura la amistad ni las solicitudes.
    /// </summary>
    Task<FriendsResult> UnblockAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reporta una cuenta con la que hay amistad, solicitud pendiente o que está bloqueada por esta cuenta. No bloquea ni
    /// cambia la caché (la UI puede ofrecer <see cref="BlockAsync"/> después). Un reporte abierto repetido no se duplica
    /// en el servidor y también devuelve éxito. Valida en local el comentario (<see cref="ReportRules.ValidateComment"/>:
    /// obligatorio con <see cref="ReportReason.Other"/>, máximo <see cref="ReportRules.CommentMaxLength"/>) y devuelve
    /// <see cref="FriendsResultStatus.ValidationFailed"/> con el campo <see cref="FriendFields.Comment"/>. Fallos propios:
    /// <see cref="FriendsResultStatus.AccountNotFound"/> y <see cref="FriendsResultStatus.ReportLimitReached"/>.
    /// </summary>
    /// <param name="comment">Opcional; se recortan los espacios y uno vacío no se envía.</param>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="reason"/> no es un valor definido.</exception>
    Task<FriendsResult> ReportAsync(Guid accountId, ReportReason reason, string? comment,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ajustes de privacidad según el servidor. Si la consulta falla, <see cref="FriendsResult{T}.Value"/> trae el último
    /// valor conocido de esta cuenta si lo hay.
    /// </summary>
    Task<FriendsResult<PrivacySettings>> GetPrivacyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Activa o desactiva «Aceptar solicitudes nuevas». Desactivado, nadie puede canjear el código de esta cuenta
    /// (reciben <see cref="FriendsResultStatus.RequestsClosed"/>), pero el código no se borra. Devuelve el valor confirmado.
    /// </summary>
    Task<FriendsResult<PrivacySettings>> SetAcceptsFriendRequestsAsync(bool acceptsFriendRequests,
        CancellationToken cancellationToken = default);

    // Etapa 3: los ajustes de compartir automático viven aquí, junto a «Aceptar solicitudes», porque comparten endpoint
    // (/me/privacy), caché y aislamiento por cuenta. Es la única fuente de verdad de la app (SharingService los lee aquí).

    /// <summary>
    /// Cambia «Compartir automáticamente los logros nuevos» y/o «... las metas semanales cumplidas» (null = sin cambio).
    /// Si aún no se conoce «Aceptar solicitudes», lo consulta antes (el PUT lo exige). Devuelve el valor confirmado.
    /// Activarlos nunca publica nada de forma retroactiva.
    /// </summary>
    /// <exception cref="ArgumentException">Si los dos son null.</exception>
    Task<FriendsResult<PrivacySettings>> SetAutoShareAsync(bool? autoShareAchievements, bool? autoShareWeeklyGoals,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Se lanza tras confirmar el servidor que se eliminó una amistad o se bloqueó a una cuenta (también cuando bloquear
    /// responde que ya no había relación). Puede llegar desde cualquier hilo. Quien se suscribe debe desuscribirse.
    /// </summary>
    event EventHandler<FriendRelationshipEndedEventArgs>? RelationshipEnded;

    /// <summary>
    /// Se lanza cada vez que el servidor devuelve los ajustes de privacidad de la cuenta vigente (al consultarlos o al
    /// cambiarlos). Puede llegar desde cualquier hilo. Quien se suscribe debe desuscribirse.
    /// </summary>
    event EventHandler<PrivacySettingsChangedEventArgs>? PrivacyChanged;
}

/// <summary>Fin de la relación con <see cref="AccountId"/> (amistad eliminada o cuenta bloqueada) en la cuenta <see cref="OwnerAccountId"/>.</summary>
public sealed class FriendRelationshipEndedEventArgs(Guid ownerAccountId, Guid accountId, bool blocked) : EventArgs
{
    public Guid OwnerAccountId { get; } = ownerAccountId;
    public Guid AccountId { get; } = accountId;
    /// <summary>true si fue un bloqueo; false si se eliminó la amistad.</summary>
    public bool Blocked { get; } = blocked;
}

/// <summary>Ajustes de privacidad confirmados por el servidor para la cuenta <see cref="AccountId"/>.</summary>
public sealed class PrivacySettingsChangedEventArgs(Guid accountId, PrivacySettings settings) : EventArgs
{
    public Guid AccountId { get; } = accountId;
    public PrivacySettings Settings { get; } = settings;
}
