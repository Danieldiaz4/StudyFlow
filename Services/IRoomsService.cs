using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Salas de estudio con Pomodoro compartido (etapa 5). Requiere cuenta y servidor; el resto de la app no depende de él. No
/// lanza por fallos de red, servidor, sesión o base de datos (van en el resultado); solo
/// <see cref="OperationCanceledException"/> si se cancela y <see cref="ArgumentException"/> ante argumentos vacíos o null.
/// <para>
/// La participación se guarda en SQLite (<see cref="ActiveRoomSession"/>): el estudio personal sigue contando sin conexión y
/// con la app en segundo plano o cerrada, hasta que la persona sale o la sala termina. Entonces se guarda una
/// <see cref="StudySession"/> del objetivo elegido con el tiempo de estudio (sin descansos) y se lanzan los mismos avisos que
/// al terminar una sesión local (logros, compartir y retos).
/// </para>
/// <para>
/// La fase no se pide cada segundo: <see cref="CurrentPhase"/> se calcula con los tramos de la última respuesta y la hora del
/// servidor estimada con <see cref="ClockOffset"/>. <see cref="StateChanged"/> puede llegar desde cualquier hilo: el
/// ViewModel lo pasa a la UI.
/// </para>
/// </summary>
public interface IRoomsService
{
    /// <summary>Último estado conocido de la sala en la que está la persona (o de la última consultada), o null.</summary>
    RoomState? Current { get; }

    /// <summary>Hay una participación guardada en este dispositivo (bloquea las sesiones locales).</summary>
    bool HasActiveRoom { get; }

    /// <summary>
    /// La última consulta de la sala falló por red o servidor: la sala se proyecta con los últimos tramos conocidos (una sala en
    /// marcha sigue en marcha). Vuelve a false con la siguiente respuesta.
    /// </summary>
    bool IsConnectionLost { get; }

    /// <summary>Desfase <c>serverNowUtc − hora local</c> de la última respuesta (corregido con la mitad del tiempo de ida y vuelta).</summary>
    TimeSpan ClockOffset { get; }

    /// <summary>
    /// Fase de <see cref="Current"/> en este instante con la hora del servidor estimada. <see cref="RoomPhaseKind.None"/> sin
    /// sala, en <c>lobby</c>, al terminar o con el plan cumplido. Barata: se puede leer cada segundo.
    /// </summary>
    RoomPhase CurrentPhase { get; }

    /// <summary>Tiempo de estudio propio contado hasta ahora en la sala activa (cero sin sala activa).</summary>
    TimeSpan MyStudiedTime { get; }

    /// <summary>Resumen de la última participación cerrada en esta ejecución (para «Sala terminada · has estudiado…»), o null.</summary>
    RoomFinishSummary? LastFinished { get; }

    /// <summary>Se lanza al cambiar el estado, la conexión o la participación. Desde cualquier hilo; quien se suscribe debe desuscribirse.</summary>
    event EventHandler? StateChanged;

    /// <summary>
    /// Crea una sala y entra como organizador, apuntando el estudio a <paramref name="goalId"/> (objetivo activo). Valida el plan
    /// en local (<see cref="RoomPlan.Validate"/>). Fallos propios: <see cref="RoomsResultStatus.LocalSessionActive"/>,
    /// <see cref="RoomsResultStatus.AlreadyInRoom"/>, <see cref="RoomsResultStatus.GoalNotAvailable"/>,
    /// <see cref="RoomsResultStatus.ValidationFailed"/>, <see cref="RoomsResultStatus.RoomLimit"/>.
    /// El código en claro viene en <see cref="RoomState.Code"/>.
    /// </summary>
    Task<RoomsResult<RoomState>> CreateRoomAsync(RoomPlan plan, string goalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Se une con un código (se normaliza: sin espacios ni guiones, en mayúsculas). Fallos propios:
    /// <see cref="RoomsResultStatus.LocalSessionActive"/>, <see cref="RoomsResultStatus.AlreadyInRoom"/>,
    /// <see cref="RoomsResultStatus.GoalNotAvailable"/>, <see cref="RoomsResultStatus.ValidationFailed"/> (campo
    /// <see cref="RoomFields.Code"/>), <see cref="RoomsResultStatus.InvalidCode"/>, <see cref="RoomsResultStatus.NotFriends"/>,
    /// <see cref="RoomsResultStatus.RoomFull"/>, <see cref="RoomsResultStatus.RoomLimit"/>, <see cref="RoomsResultStatus.Removed"/>,
    /// <see cref="RoomsResultStatus.AccountBlocked"/> y <see cref="RoomsResultStatus.BlockedByAccount"/>.
    /// </summary>
    Task<RoomsResult<RoomState>> JoinAsync(string code, string goalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sala abierta de la cuenta en el servidor (null si no hay). Siempre consulta al servidor, que decide la caducidad. Si la
    /// sala guardada en local ya terminó, ya no la muestra el servidor o es de otra cuenta, la finaliza
    /// (<see cref="RoomsResult.Finished"/>). Sin red la conserva y devuelve el fallo, salvo que supere el límite local
    /// (<see cref="RoomLimits.OfflineExpiry"/>). Antes envía la salida pendiente (<see cref="LeaveLocallyAsync"/>). Una sala
    /// que este dispositivo no sigue se devuelve con <see cref="RoomState.GoalId"/> null.
    /// </summary>
    Task<RoomsResult<RoomState?>> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Latido de presencia y estado (cada 5 s con la sala visible). Al recibir <c>ended</c> o un 404 finaliza la participación
    /// (<see cref="RoomsResult.Finished"/>; un 404 devuelve <see cref="RoomsResultStatus.NotFound"/>).
    /// </summary>
    Task<RoomsResult<RoomState>> RefreshAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Inicia (solo organizador, en <c>lobby</c> y con 2 dentro). Fallos: Forbidden, InvalidState, NotEnoughParticipants, NotFound.</summary>
    Task<RoomsResult<RoomState>> StartAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Pausa (solo organizador; idempotente). Fallos: Forbidden, InvalidState, NotFound.</summary>
    Task<RoomsResult<RoomState>> PauseAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Reanuda (solo organizador; idempotente). Fallos: Forbidden, InvalidState, NotFound.</summary>
    Task<RoomsResult<RoomState>> ResumeAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Termina la sala para todos (solo organizador) y finaliza la participación propia. Fallos: Forbidden, NotFound.</summary>
    Task<RoomsResult<RoomState>> EndAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sale de la sala (si es el organizador, termina para todos) y finaliza la participación propia. Sin red no sale: devuelve
    /// el fallo y la participación sigue contando (la UI puede ofrecer <see cref="LeaveLocallyAsync"/>). También vale para una
    /// sala que este dispositivo no sigue (solo sale en el servidor).
    /// </summary>
    Task<RoomsResult<RoomState>> LeaveAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Salir igualmente» sin red: finaliza la participación seguida en este instante (<see cref="RoomFinishReason.Left"/>) y
    /// deja pendiente la salida en el servidor, ligada a la cuenta. Se envía en la siguiente consulta o recuperación con red;
    /// si el servidor responde que la sala terminó o no existe, se descarta. Fallos: <see cref="RoomsResultStatus.NotFound"/>
    /// (no es la sala seguida) y <see cref="RoomsResultStatus.LocalStorageFailed"/> (la participación sigue).
    /// </summary>
    Task<RoomsResult> LeaveLocallyAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Regenera el código (solo organizador; invalida el anterior). El nuevo viene en <see cref="RoomState.Code"/>.</summary>
    Task<RoomsResult<RoomState>> RegenerateCodeAsync(Guid roomId, CancellationToken cancellationToken = default);

    /// <summary>Expulsa a un participante (solo organizador; idempotente). Expulsarse a sí mismo: ValidationFailed.</summary>
    Task<RoomsResult<RoomState>> RemoveParticipantAsync(Guid roomId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recuperación al arrancar o volver a primer plano: lee la fila local y, si existe, hace <see cref="GetCurrentAsync"/>.
    /// Nunca lanza (salvo cancelación). La app la pide con <see cref="IRoomSignals.RequestRecovery"/>.
    /// </summary>
    Task RecoverAsync(CancellationToken cancellationToken = default);

    /// <summary>Olvida <see cref="LastFinished"/> (tras mostrar el resumen).</summary>
    void ClearLastFinished();
}
