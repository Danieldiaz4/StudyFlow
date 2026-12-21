namespace StudyFlow.Services;

/// <summary>Salida de una sala hecha solo en local (sin red) que falta comunicar al servidor con esa cuenta.</summary>
public sealed record PendingRoomLeave(Guid RoomId, Guid AccountId);

/// <summary>
/// Guarda como máximo una <see cref="PendingRoomLeave"/>. <see cref="RoomsService"/> la envía en la siguiente consulta con red
/// y la descarta al confirmarse o si el servidor responde que la sala terminó o ya no existe. Las implementaciones no lanzan.
/// </summary>
public interface IPendingRoomLeaveStore
{
    PendingRoomLeave? Get();

    void Set(PendingRoomLeave pending);

    void Clear();
}

/// <summary>Respaldo en memoria (tests y si no se registra otro): la salida pendiente no sobrevive a cerrar la app.</summary>
public sealed class InMemoryPendingRoomLeaveStore : IPendingRoomLeaveStore
{
    private PendingRoomLeave? _pending;

    public PendingRoomLeave? Get() => Volatile.Read(ref _pending);

    public void Set(PendingRoomLeave pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        Volatile.Write(ref _pending, pending);
    }

    public void Clear() => Volatile.Write(ref _pending, null);
}
