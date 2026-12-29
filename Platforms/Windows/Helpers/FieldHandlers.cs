using Microsoft.Maui.Handlers;
using WinTextBox = Microsoft.UI.Xaml.Controls.TextBox;
using WinBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;
using WinColors = Microsoft.UI.Colors;
using WinThickness = Microsoft.UI.Xaml.Thickness;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Quita el borde y el fondo propios del <c>TextBox</c> de WinUI: el aspecto del campo lo da el <c>Border</c> con estilo
/// <c>Field</c> que envuelve cada <c>Entry</c> o <c>Editor</c>, como en Android (<c>Platforms/Android/Helpers/FieldHandlers</c>). Sin esto
/// se veía un segundo borde dentro del campo. Los estados de ratón y foco de WinUI leen estos recursos de la plantilla,
/// así que se sustituyen en el propio control (estilo ligero) y no solo la propiedad.
/// Lo mismo con el <c>ComboBox</c> de cada <c>Picker</c>, cuyo título además pasa a texto de ejemplo.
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
    // El pincel se crea en el primer uso, ya en el hilo de la UI, y lo comparten todos los campos.
    private static WinBrush? _transparent;

    public static void RemoveTextBoxChrome()
    {
        EntryHandler.Mapper.AppendToMapping("NoTextBoxChrome", (handler, _) => RemoveChrome(handler.PlatformView));
        EditorHandler.Mapper.AppendToMapping("NoTextBoxChrome", (handler, _) => RemoveChrome(handler.PlatformView));
    }

    private static void RemoveChrome(WinTextBox textBox)
    {
        var resources = textBox.Resources;
        _transparent ??= new WinBrush(WinColors.Transparent);
        foreach (var key in TransparentBrushKeys) resources[key] = _transparent;
        foreach (var key in ZeroThicknessKeys) resources[key] = new WinThickness(0);
    }

    private static readonly string[] ComboBoxTransparentBrushKeys =
    [
        "ComboBoxBackground", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ComboBoxBackgroundDisabled",
        "ComboBoxBackgroundFocused", "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundBorderBrushFocused",
        "ComboBoxBackgroundBorderBrushUnfocused", "ComboBoxItemPillFillBrush",
        "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "ComboBoxBorderBrushDisabled",
    ];

    /// <summary>
    /// MAUI pone <c>Picker.Title</c> como cabecera encima del <c>ComboBox</c>: no cabía en los 48 de alto del campo (salía
    /// recortado) y su color no seguía el tema. Aquí se muestra dentro, como texto de ejemplo, igual que en Android.
    /// MAUI crea la cabecera tanto al aplicar <c>Title</c> como <c>TitleColor</c>: se quita después de los dos.
    /// </summary>
    public static void FitComboBoxInField()
    {
        PickerHandler.Mapper.AppendToMapping(nameof(Microsoft.Maui.IPicker.Title), UseTitleAsPlaceholder);
        PickerHandler.Mapper.AppendToMapping(nameof(Microsoft.Maui.IPicker.TitleColor), UseTitleAsPlaceholder);
        PickerHandler.Mapper.AppendToMapping("NoComboBoxChrome", (handler, _) =>
        {
            var comboBox = handler.PlatformView;
            comboBox.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;
            _transparent ??= new WinBrush(WinColors.Transparent);
            foreach (var key in ComboBoxTransparentBrushKeys) comboBox.Resources[key] = _transparent;
        });
    }

    private static void UseTitleAsPlaceholder(IPickerHandler handler, Microsoft.Maui.IPicker picker)
    {
        var comboBox = handler.PlatformView;
        comboBox.Header = null;
        comboBox.HeaderTemplate = null;
        comboBox.PlaceholderText = picker.Title ?? string.Empty;
    }
}
