namespace StudyFlow.Services;

/// <summary>
/// Indica si la app está en primer plano y desde cuándo. Lo actualiza <c>App</c> con el ciclo de vida de la ventana; decide
/// en móvil si un aviso lo da nuestro tono o la notificación del sistema.
/// </summary>
public sealed class AppForeground(TimeProvider time)
{
    private readonly Lock _sync = new();
    private object? _window;
    private DateTimeOffset _since;

    public bool IsForeground { get { lock (_sync) return _window is not null; } }

    /// <summary>La app está en primer plano y ya lo estaba en <paramref name="at"/>.</summary>
    public bool IsForegroundSince(DateTimeOffset at) { lock (_sync) return _window is not null && _since <= at; }

    public void Enter(object window)
    {
        lock (_sync)
        {
            if (_window is null) _since = time.GetUtcNow();
            _window = window;
        }
    }

    /// <summary>Solo cuenta la última ventana: en Android, la anterior puede pararse después de abrirse la nueva.</summary>
    public void Leave(object window)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_window, window)) _window = null;
        }
    }
}
