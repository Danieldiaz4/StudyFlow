using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Retos cooperativos de la cuenta vigente (etapa 4). Requiere cuenta y servidor; el resto de la app no depende de él. No
/// lanza por fallos de red, servidor o sesión (van en el resultado); solo <see cref="OperationCanceledException"/> si se
/// cancela y <see cref="ArgumentException"/> ante un identificador vacío o una lista null.
/// <para>
/// Caché solo en memoria, ligada a la cuenta: se vacía al cerrar sesión, al caducar la sesión o al cambiar de cuenta, y
/// una respuesta de una cuenta anterior nunca se guarda ni se devuelve (<see cref="ChallengesResultStatus.AccountChanged"/>).
/// Cada cambio confirmado por el servidor actualiza la lista y el detalle en caché. Un 404 <c>not_found</c> quita el reto
/// de la caché (<see cref="ChallengesResultStatus.NotFound"/>).
/// </para>
/// </summary>
public interface IChallengesService
{
    /// <summary>
    /// Invitaciones, retos en curso y terminados. Sin <paramref name="forceRefresh"/> devuelve la caché si existe
    /// (<see cref="ChallengesOverview.IsFromCache"/>); si no, consulta el servidor. Si la consulta falla,
    /// <see cref="ChallengesResult{T}.Value"/> trae la caché de esta cuenta si la hay.
    /// </summary>
    Task<ChallengesResult<ChallengesOverview>> GetChallengesAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lista en caché de la cuenta vigente (<see cref="ChallengesOverview.IsFromCache"/>) o null si no hay; nunca consulta
    /// el servidor. Sirve para enseñar algo al abrir «Retos» mientras se pide la lista actualizada.
    /// </summary>
    ChallengesOverview? GetCachedChallenges();

    /// <summary>
    /// Detalle en caché de la cuenta vigente (<see cref="ChallengeDetail.IsFromCache"/>) o null si aún no se ha abierto; nunca
    /// consulta el servidor. Sirve para poner caras al reto destacado de «Retos» sin pedir un detalle por reto.
    /// </summary>
    ChallengeDetail? GetCachedChallenge(Guid challengeId);

    /// <summary>
    /// Detalle de un reto. Sin <paramref name="forceRefresh"/> devuelve la caché si existe
    /// (<see cref="ChallengeDetail.IsFromCache"/>). Si la consulta falla (salvo <see cref="ChallengesResultStatus.NotFound"/>),
    /// <see cref="ChallengesResult{T}.Value"/> trae la caché de esta cuenta si la hay.
    /// </summary>
    Task<ChallengesResult<ChallengeDetail>> GetChallengeAsync(Guid challengeId, bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fechas de inicio que se pueden elegir ahora (de mañana a +30 días en la zona del dispositivo, que será la del reto).
    /// </summary>
    ChallengeStartDateRange GetStartDateRange();

    /// <summary>
    /// Crea un reto con la zona IANA del dispositivo. Valida en local con <see cref="ChallengeRules"/> (título recortado
    /// 1–60, meta 15–3000, fecha en <see cref="GetStartDateRange"/>, máximo 5 invitados) y devuelve
    /// <see cref="ChallengesResultStatus.ValidationFailed"/> con todos los campos que fallan (<see cref="ChallengeFields"/>).
    /// Fallos propios: <see cref="ChallengesResultStatus.InvalidTimeZone"/>, <see cref="ChallengesResultStatus.NotFriends"/>,
    /// <see cref="ChallengesResultStatus.ChallengeLimit"/> y <see cref="ChallengesResultStatus.ParticipantLimit"/>.
    /// </summary>
    /// <param name="inviteeIds">Cuentas de amistades (se quitan los duplicados); puede estar vacía.</param>
    Task<ChallengesResult<ChallengeDetail>> CreateChallengeAsync(string title, DateOnly startDate, int goalMinutes,
        IReadOnlyCollection<Guid> inviteeIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Invita a más amistades (solo organizador y antes del inicio; al menos una, máximo 5 por llamada; campo
    /// <see cref="ChallengeFields.AccountIds"/>). Reinvitar a quien rechazó o fue retirado vuelve a invitarlo. Fallos
    /// propios: <see cref="ChallengesResultStatus.Forbidden"/>, <see cref="ChallengesResultStatus.ChallengeStarted"/>,
    /// <see cref="ChallengesResultStatus.ParticipantLimit"/>, <see cref="ChallengesResultStatus.NotFriends"/> y
    /// <see cref="ChallengesResultStatus.NotFound"/>.
    /// </summary>
    Task<ChallengesResult<ChallengeDetail>> InviteAsync(Guid challengeId, IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken = default);

    /// <summary>Retira una invitación pendiente (idempotente). Mismos fallos que <see cref="InviteAsync"/> salvo los de límite y amistad.</summary>
    Task<ChallengesResult<ChallengeDetail>> RevokeInvitationAsync(Guid challengeId, Guid accountId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Acepta la invitación con una meta (validada en local; campo <see cref="ChallengeFields.GoalMinutes"/>). Fallos propios:
    /// <see cref="ChallengesResultStatus.ChallengeLimit"/>, <see cref="ChallengesResultStatus.ChallengeStarted"/>,
    /// <see cref="ChallengesResultStatus.AccountBlocked"/>, <see cref="ChallengesResultStatus.BlockedByAccount"/> y
    /// <see cref="ChallengesResultStatus.NotFound"/>.
    /// </summary>
    Task<ChallengesResult<ChallengeDetail>> AcceptAsync(Guid challengeId, int goalMinutes, CancellationToken cancellationToken = default);

    /// <summary>Rechaza la invitación (idempotente) y la quita de la caché.</summary>
    Task<ChallengesResult> DeclineAsync(Guid challengeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cambia la meta propia antes del inicio (validada en local; campo <see cref="ChallengeFields.GoalMinutes"/>). Fallos
    /// propios: <see cref="ChallengesResultStatus.ChallengeStarted"/> y <see cref="ChallengesResultStatus.NotFound"/>.
    /// </summary>
    Task<ChallengesResult<ChallengeDetail>> UpdateGoalAsync(Guid challengeId, int goalMinutes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Abandona el reto (idempotente). El organizador antes del inicio lo cancela para todos
    /// (<see cref="ChallengeDetail.LeavingCancelsChallenge"/>). Fallos propios: <see cref="ChallengesResultStatus.ChallengeEnded"/>
    /// y <see cref="ChallengesResultStatus.NotFound"/>.
    /// </summary>
    Task<ChallengesResult<ChallengeDetail>> LeaveAsync(Guid challengeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Envía, para cada reto en que la cuenta está activa y la hora está entre el inicio y el cierre de envíos, el conjunto
    /// de sesiones locales que tocan su periodo. Solo corre una sincronización a la vez: si se pide otra mientras tanto,
    /// se repite una sola vez al terminar, y esta tarea termina con el resultado de esa repetición. Usa la lista en caché
    /// si es reciente; si no, la pide. No reenvía un conjunto ya confirmado en esta ejecución. Un 409
    /// <c>submission_closed</c> no se reintenta. Sin sesión, red o servidor devuelve el fallo sin hacer nada más. La
    /// cancelación solo deja de esperar: la sincronización sigue en segundo plano.
    /// Al abrir «Retos» se llama antes de <see cref="GetChallengesAsync"/> con <c>forceRefresh</c>, para que la lista
    /// pedida ya refleje los minutos enviados.
    /// </summary>
    Task<ChallengesResult> SyncContributionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Se lanza cuando una sincronización cambia los minutos propios contados de algún reto de la cuenta vigente (la caché
    /// ya está actualizada). Puede llegar desde cualquier hilo. Quien se suscribe debe desuscribirse.
    /// </summary>
    event EventHandler? ContributionsSynced;
}
