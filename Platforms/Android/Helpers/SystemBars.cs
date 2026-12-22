using Android.App;
using Android.Content.Res;
using Android.Views;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using Google.Android.Material.AppBar;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// Barras del sistema (estado y navegación) al cambiar el tema (del sistema o elegido en la app) con la app abierta. <c>MainActivity</c>
/// declara <c>ConfigChanges.UiMode</c>, así que la actividad no se recrea y el tema de <c>Resources/values(-night)</c>
/// (<c>windowLightStatusBar</c> y <c>systemBarColor</c>) no se vuelve a aplicar: la barra de estado de Hoy, que no tiene
/// barra de Shell, se quedaba con los iconos blancos sobre el fondo claro (prueba manual de la fase 7).
/// </summary>
public static class SystemBars
{
    public static void Apply(Activity activity, Configuration configuration)
    {
        if (activity.Window is not { } window) return;
        var isNight = (configuration.UiMode & UiMode.NightMask) == UiMode.NightYes;
        if (WindowCompat.GetInsetsController(window, window.DecorView) is not { } controller) return;
        controller.AppearanceLightStatusBars = !isNight;
        controller.AppearanceLightNavigationBars = !isNight;
        var color = new global::Android.Graphics.Color(ContextCompat.GetColor(activity, Resource.Color.systemBarColor));
        PaintAppBars(window.DecorView, color);
        // Hasta Android 14 el color de las barras sale del tema; desde Android 15 (de borde a borde) se ignora y se ve el
        // fondo de la página. Los recursos de la actividad ya llevan la configuración nueva.
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422 // Obsoleto desde Android 15, donde no se llega.
            window.SetStatusBarColor(color);
            window.SetNavigationBarColor(color);
#pragma warning restore CA1422
        }
    }

    // La barra de Shell (Tú, Juntos, Sesión…) pinta la zona de la barra de estado con el fondo del estilo MauiAppBarLayout,
    // que se resuelve al crear la vista: sin esto conserva el color del tema anterior.
    private static void PaintAppBars(global::Android.Views.View view, global::Android.Graphics.Color color)
    {
        if (view is AppBarLayout bar) bar.SetBackgroundColor(color);
        if (view is not ViewGroup group) return;
        for (var i = 0; i < group.ChildCount; i++)
        {
            if (group.GetChildAt(i) is { } child) PaintAppBars(child, color);
        }
    }
}
