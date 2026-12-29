namespace StudyFlow.Helpers;

/// <summary>Atajos de teclado de la app (design-system §9).</summary>
public enum KeyboardShortcut
{
    /// <summary>Espacio: pausa o reanuda en Sesión y Sala.</summary>
    TogglePause,
    /// <summary>Ctrl+N: nuevo objetivo en Plan e Inicio.</summary>
    NewGoal,
    /// <summary>Esc: vuelve atrás.</summary>
    GoBack,
    /// <summary>F: alterna el modo enfoque en Sesión.</summary>
    ToggleFocus,
    /// <summary>Ctrl+P: pausa la sesión; en pausa no hace nada.</summary>
    Pause,
    /// <summary>Ctrl+R: reanuda la sesión; en marcha no hace nada.</summary>
    Resume
}

public sealed class KeyboardShortcutEventArgs(KeyboardShortcut shortcut) : EventArgs
{
    public KeyboardShortcut Shortcut { get; } = shortcut;

    /// <summary>Lo marca quien atiende el atajo: deja de avisarse al resto y la tecla no llega al control con el foco.</summary>
    public bool Handled { get; set; }
}

/// <summary>
/// Atajos de teclado globales. Solo Windows los produce (<c>Platforms/Windows/Helpers/KeyboardShortcutService</c>); en
/// Android, iOS y los tests el evento no salta nunca salvo que se llame a <see cref="KeyboardShortcutDispatcher.Dispatch"/>.
/// Se lanza siempre en el hilo de la UI. Suscríbete solo mientras la pantalla está visible y desuscríbete al ocultarla.
/// </summary>
public interface IKeyboardShortcutService
{
    /// <summary>
    /// Se avisa primero al último suscrito (la pantalla visible) y se para en cuanto uno marca
    /// <see cref="KeyboardShortcutEventArgs.Handled"/>; los servicios suscritos al arrancar quedan como respaldo.
    /// </summary>
    event EventHandler<KeyboardShortcutEventArgs>? ShortcutInvoked;
}

/// <summary>
/// Reparto de los atajos a los suscriptores. Sin fuente de teclado es la implementación de respaldo de Android e iOS
/// (nunca salta); la de Windows hereda de ella y la alimenta con <c>KeyboardAccelerator</c>.
/// </summary>
public class KeyboardShortcutDispatcher : IKeyboardShortcutService
{
    public event EventHandler<KeyboardShortcutEventArgs>? ShortcutInvoked;

    /// <summary>Avisa del atajo (en el hilo de la UI). Devuelve si alguien lo atendió.</summary>
    public bool Dispatch(KeyboardShortcut shortcut)
    {
        if (ShortcutInvoked is not { } handlers) return false;
        var args = new KeyboardShortcutEventArgs(shortcut);
        var subscribers = handlers.GetInvocationList();
        for (var i = subscribers.Length - 1; i >= 0 && !args.Handled; i--)
            ((EventHandler<KeyboardShortcutEventArgs>)subscribers[i])(this, args);
        return args.Handled;
    }
}
