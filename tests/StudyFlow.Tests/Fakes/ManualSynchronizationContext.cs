namespace StudyFlow.Tests.Fakes;

/// <summary>
/// Contexto de sincronización de prueba: <see cref="Post"/> solo encola; las continuaciones y avisos se ejecutan cuando el
/// test llama a <see cref="Pump"/>, en orden de llegada, en el hilo del test.
/// </summary>
public sealed class ManualSynchronizationContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Lock _sync = new();

    /// <summary>Elementos encolados y todavía no ejecutados.</summary>
    public int Pending
    {
        get
        {
            lock (_sync) return _queue.Count;
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        ArgumentNullException.ThrowIfNull(d);
        lock (_sync) _queue.Enqueue((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state) => d(state);

    /// <summary>Ejecuta lo encolado (también lo que se encole mientras tanto) y devuelve cuántos elementos ejecutó.</summary>
    public int Pump()
    {
        var ran = 0;
        while (true)
        {
            (SendOrPostCallback Callback, object? State) item;
            lock (_sync)
            {
                if (_queue.Count == 0) return ran;
                item = _queue.Dequeue();
            }
            item.Callback(item.State);
            ran++;
        }
    }
}
