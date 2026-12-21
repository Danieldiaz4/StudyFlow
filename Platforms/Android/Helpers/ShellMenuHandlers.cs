using Android.Views;
using Google.Android.Material.BottomNavigation;
using StudyFlow.Views;
using NativeView = Android.Views.View;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>En Android Shell puede dejar la barra inferior visible en un detalle con TabBarIsVisible=False.
/// Solo se corrigen las pantallas inmersivas y se devuelve el control a Shell al salir.</summary>
public sealed class ShellMenuHandlers
{
    private bool _hidden;

    public void SyncTabs(Shell shell)
    {
        if (shell.CurrentPage is not (SessionPage or WelcomePage) && !_hidden) return;
        // Esperar al final de la transacción de navegación. Si ya cambió la página, manda la nueva.
        if (Platform.CurrentActivity?.Window?.DecorView is not { } root) return;
        root.Post(() =>
        {
            if (shell.CurrentPage is not { } page || FindBar(root) is not { } bar) return;
            _hidden = page is SessionPage or WelcomePage || !Shell.GetTabBarIsVisible(page);
            bar.Visibility = _hidden ? ViewStates.Gone : ViewStates.Visible;
        });
    }

    private static BottomNavigationView? FindBar(NativeView view)
    {
        if (view is BottomNavigationView bar) return bar;
        if (view is ViewGroup group)
            for (var i = 0; i < group.ChildCount; i++)
                if (group.GetChildAt(i) is { } child && FindBar(child) is { } found)
                    return found;
        return null;
    }
}
