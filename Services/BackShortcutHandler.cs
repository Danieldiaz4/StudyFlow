using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;

namespace StudyFlow.Services;

/// <summary>
/// Esc vuelve a la página anterior (design-system §9) si hay una página de detalle abierta. Se suscribe al arrancar, así
/// que la pantalla visible recibe el atajo antes y puede quedárselo. Las pestañas raíz no hacen nada con Esc.
/// </summary>
public sealed class BackShortcutHandler(IKeyboardShortcutService shortcuts, INavigationService navigation,
    ILogger<BackShortcutHandler> logger) : IDisposable
{
    private bool _started;
    private bool _navigating;

    /// <summary>Última navegación lanzada (para tests).</summary>
    internal Task LastNavigation { get; private set; } = Task.CompletedTask;

    public void Start()
    {
        if (_started) return;
        _started = true;
        shortcuts.ShortcutInvoked += OnShortcutInvoked;
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        shortcuts.ShortcutInvoked -= OnShortcutInvoked;
    }

    private void OnShortcutInvoked(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut != KeyboardShortcut.GoBack) return;
        // Dos Esc seguidos no retroceden dos páginas: el segundo se consume mientras dura la navegación.
        if (_navigating) { e.Handled = true; return; }
        if (!navigation.CanGoBack) return;
        e.Handled = true;
        LastNavigation = GoBackAsync();
    }

    private async Task GoBackAsync()
    {
        _navigating = true;
        try
        {
            await navigation.GoToAsync("..");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Back navigation from the Esc shortcut failed.");
        }
        finally
        {
            _navigating = false;
        }
    }
}
