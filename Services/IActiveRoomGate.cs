namespace StudyFlow.Services;

/// <summary>
/// Indica si la persona está en una sala de estudio, para que <see cref="StudySessionService"/> no permita iniciar una
/// sesión local sin depender de <see cref="RoomsService"/> (que depende de él) ni crearlo en el arranque.
/// </summary>
public interface IActiveRoomGate
{
    bool HasActiveRoom { get; }

    /// <summary>
    /// Valor leído de SQLite (fila <c>ActiveRoomSession</c>) al restaurar la sesión local, antes de que exista
    /// <see cref="RoomsService"/>. Se ignora si el servicio de salas ya fijó el valor (el suyo es más reciente).
    /// true si el valor cambió.
    /// </summary>
    bool InitializeFromStorage(bool hasActiveRoom);
}

/// <summary>
/// Implementación sin dependencias de <see cref="IActiveRoomGate"/>. La actualiza <see cref="RoomsService"/> al leer, crear o
/// cerrar la fila local de la sala (y la reserva mientras se crea o se une), y <see cref="StudySessionService"/> al
/// restaurar. Segura entre hilos.
/// </summary>
public sealed class ActiveRoomGate : IActiveRoomGate
{
    private readonly Lock _sync = new();
    private bool _hasActiveRoom;
    private bool _setByRooms;

    public bool HasActiveRoom { get { lock (_sync) return _hasActiveRoom; } }

    /// <summary>Cambia el valor (lo llama el servicio de salas, que manda sobre la lectura inicial); true si era distinto.</summary>
    public bool Set(bool hasActiveRoom)
    {
        lock (_sync)
        {
            _setByRooms = true;
            if (_hasActiveRoom == hasActiveRoom) return false;
            _hasActiveRoom = hasActiveRoom;
            return true;
        }
    }

    public bool InitializeFromStorage(bool hasActiveRoom)
    {
        lock (_sync)
        {
            if (_setByRooms || _hasActiveRoom == hasActiveRoom) return false;
            _hasActiveRoom = hasActiveRoom;
            return true;
        }
    }
}
