using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Compartir logros y metas semanales, actividad, perfiles de amistades, reacciones y vitrina (etapa 3). Requiere cuenta
/// y servidor; el resto de la app no depende de él. No lanza por fallos de red, servidor o sesión (van en el resultado);
/// solo <see cref="OperationCanceledException"/> si se cancela y <see cref="ArgumentException"/> ante argumentos no válidos.
/// <para>
/// Publicar y retirar pasan por una cola en SQLite ligada a la cuenta (<see cref="SocialOutboxEntry"/>): funcionan sin
/// conexión y se envían en orden, de una en una, cuando hay red. El resto (estado confirmado, actividad, perfiles) es
/// caché solo en memoria ligada a la cuenta: se vacía al cerrar sesión, al caducar la sesión o al cambiar de cuenta, y
/// una respuesta de una cuenta anterior nunca se guarda ni se devuelve (<see cref="SharingResultStatus.AccountChanged"/>).
/// </para>
/// <para>
/// Los ajustes de compartir automático no están aquí: son parte de la privacidad de <see cref="IFriendsService"/>
/// (<see cref="IFriendsService.SetAutoShareAsync"/>, <see cref="PrivacySettings"/>).
/// </para>
/// </summary>
public interface ISharingService
{
    /// <summary>
    /// Cambió el estado de compartir de algún logro propio (se encoló, se confirmó o se descartó una operación) o se vació
    /// la caché por un cambio de cuenta. La UI vuelve a pedir <see cref="GetMySharingStateAsync"/> (sin forzar: es
    /// memoria). Puede llegar desde cualquier hilo.
    /// </summary>
    event EventHandler? SharingStateChanged;

    /// <summary>
    /// Cambió la actividad en memoria sin que la UI lo pidiera: se retiró una publicación propia, se eliminó una amistad o
    /// se bloqueó a alguien (sus publicaciones desaparecen) o cambió la cuenta. La UI vuelve a pedir la primera página.
    /// Puede llegar desde cualquier hilo.
    /// </summary>
    event EventHandler? ActivityChanged;

    /// <summary>
    /// Estado de cada logro del catálogo: <see cref="AchievementShareState.Pending"/> si hay una publicación en la cola,
    /// <see cref="AchievementShareState.NotShared"/> si hay una retirada en la cola o no hay publicación, y
    /// <see cref="AchievementShareState.Shared"/> si el servidor la confirmó. Sin <paramref name="forceRefresh"/>, usa lo
    /// confirmado en memoria si ya se consultó en esta ejecución. Si la consulta falla, <see cref="SharingResult{T}.Value"/>
    /// trae lo conocido (con <see cref="MySharingState.IsServerStateKnown"/> = false si nunca se pudo consultar).
    /// </summary>
    Task<SharingResult<MySharingState>> GetMySharingStateAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Encola la publicación de un logro desbloqueado en este dispositivo y lanza el envío en segundo plano (no lo
    /// espera). Éxito = encolado (estado <see cref="AchievementShareState.Pending"/>). Fallos: <see cref="SharingResultStatus.NotSignedIn"/>,
    /// <see cref="SharingResultStatus.StorageFailed"/>, <see cref="SharingResultStatus.NotUnlocked"/>.
    /// </summary>
    Task<SharingResult> ShareAchievementAsync(string achievementId, CancellationToken cancellationToken = default);

    /// <summary>Encola la retirada del logro (sustituye una publicación pendiente) y lanza el envío. Mismos fallos que compartir, salvo NotUnlocked.</summary>
    Task<SharingResult> RetractAchievementAsync(string achievementId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Encola «ha cumplido su meta semanal» (solo la global: minutos y semana) y lanza el envío. Valida en local que
    /// <paramref name="weekStart"/> sea lunes y no futuro y que los minutos estén entre 1 y 10 080
    /// (<see cref="SharingResultStatus.ValidationFailed"/>). Una publicación por semana y cuenta.
    /// </summary>
    Task<SharingResult> ShareWeeklyGoalAsync(DateOnly weekStart, int goalMinutes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retira una publicación propia de la actividad (logro o meta): la quita al momento de la caché, encola la retirada y
    /// lanza el envío.
    /// </summary>
    /// <exception cref="ArgumentException">Si no es propia (<see cref="ActivityItem.IsOwn"/>).</exception>
    Task<SharingResult> RetractPostAsync(ActivityItem item, CancellationToken cancellationToken = default);

    /// <summary>
    /// Envía la cola de la cuenta vigente en orden, de una en una. Si ya hay un vaciado en curso no empieza otro: ese
    /// vuelve a leer la cola al terminar y esta llamada espera a que acabe. Nunca lanza por fallos (se registran); un 4xx
    /// definitivo descarta la operación y los fallos de red, 5xx o 429 la conservan para el siguiente intento. Cancelar
    /// solo deja de esperar.
    /// </summary>
    Task FlushOutboxAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sin <paramref name="cursor"/>, la primera página (sustituye la caché); con el <see cref="ActivityPage.NextCursor"/>
    /// de la última página, la siguiente (se acumula). Si la primera página falla, <see cref="SharingResult{T}.Value"/>
    /// trae la caché con <see cref="ActivityPage.IsFromCache"/>. Fallo propio: <see cref="SharingResultStatus.InvalidCursor"/>.
    /// </summary>
    Task<SharingResult<ActivityPage>> GetFeedAsync(string? cursor = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Perfil de una amistad (vitrina y logros compartidos). <see cref="SharingResultStatus.NotFound"/> si ya no hay
    /// amistad o hay un bloqueo (se olvida de la caché). Si falla por otra causa, <see cref="SharingResult{T}.Value"/> trae
    /// la caché con <see cref="FriendProfile.IsFromCache"/>.
    /// </summary>
    Task<SharingResult<FriendProfile>> GetFriendProfileAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pone o sustituye la reacción propia; con <paramref name="type"/> null la retira (idempotente). Pulsar la reacción
    /// que ya es la propia debe llamar con null (lo decide la UI con <see cref="ReactionSummary.Mine"/>). Actualiza la
    /// caché de la actividad. Fallos propios: <see cref="SharingResultStatus.NotFound"/> (se quita de la caché) y
    /// <see cref="SharingResultStatus.OwnPost"/>.
    /// </summary>
    Task<SharingResult<ReactionSummary>> ReactAsync(Guid postId, ReactionType? type, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publica la vitrina con los logros de <paramref name="achievementIds"/> (en orden, hasta 3) que el servidor ya tiene
    /// compartidos; los demás se omiten. Devuelve los publicados. Pensado para llamarse en segundo plano al cambiar la
    /// vitrina local.
    /// </summary>
    /// <exception cref="ArgumentException">Más de 3, repetidos o fuera del catálogo.</exception>
    Task<SharingResult<IReadOnlyList<string>>> PublishShowcaseAsync(IReadOnlyList<string> achievementIds,
        CancellationToken cancellationToken = default);
}
