using Microsoft.Maui.Handlers;
using WinBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using WinColors = Microsoft.UI.Colors;
using WinThickness = Microsoft.UI.Xaml.Thickness;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Quita el borde y el fondo propios del <c>TextBox</c> de WinUI: el aspecto del campo lo da el <c>Border</c> con estilo
/// <c>Field</c> que envuelve cada <c>Entry</c>, como en Android (<c>Platforms/Android/Helpers/FieldHandlers</c>). Sin esto
/// se veía un segundo borde dentro del campo. Los estados de ratón y foco de WinUI leen estos recursos de la plantilla,
/// así que se sustituyen en el propio control (estilo ligero) y no solo la propiedad.
/// </summary>
public static class FieldHandlers
{
    private static readonly string[] TransparentBrushKeys =
    [
        "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
        "TextControlBackgroundDisabled", "TextControlBorderBrush", "TextControlBorderBrushPointerOver",
        "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
    ];

    private static readonly string[] ZeroThicknessKeys =
        ["TextControlBorderThemeThickness", "TextControlBorderThemeThicknessFocused"];

    // Sin el subrayado de foco de WinUI, el foco lo marca el Border Field con su DataTrigger IsFocused (Stroke Brand de 2).
    // El pincel se crea en el primer uso, ya en el hilo de la UI, y lo comparten todas las Entry.
    private static WinBrush? _transparent;

    public static void RemoveTextBoxChrome() =>
        EntryHandler.Mapper.AppendToMapping("NoTextBoxChrome", (handler, _) =>
        {
            var resources = handler.PlatformView.Resources;
            _transparent ??= new WinBrush(WinColors.Transparent);
            foreach (var key in TransparentBrushKeys) resources[key] = _transparent;
            foreach (var key in ZeroThicknessKeys) resources[key] = new WinThickness(0);
        });
}
