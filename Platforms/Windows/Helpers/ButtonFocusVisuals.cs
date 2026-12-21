using Microsoft.Maui.Handlers;
using WinThickness = Microsoft.UI.Xaml.Thickness;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Anillo de foco de teclado de los botones en Windows (design-system §10): 2 de <c>Brand</c> a 2 de distancia del
/// botón. Es el foco visual nativo de WinUI, que solo aparece al navegar con el teclado. El estado <c>Focused</c> de
/// MAUI también salta al hacer clic con el ratón, así que no sirve para esto.
/// Los colores (<c>SystemControlFocusVisualPrimaryBrush</c> y <c>SecondaryBrush</c>) están en los ThemeDictionaries de
/// <c>Platforms/Windows/App.xaml</c>, así que siguen al tema sin recrear la página. Aquí solo se fija la geometría.
/// </summary>
public static class ButtonFocusVisuals
{
    public static void UseBrandRing() =>
        ButtonHandler.Mapper.AppendToMapping("BrandFocusRing", (handler, _) =>
        {
            var button = handler.PlatformView;
            button.UseSystemFocusVisuals = true;
            // Exterior: 2 de Brand. Interior: 2 de Bg, que hace de separación con el botón.
            button.FocusVisualPrimaryThickness = new WinThickness(2);
            button.FocusVisualSecondaryThickness = new WinThickness(2);
            button.FocusVisualMargin = new WinThickness(-4);
        });
}
