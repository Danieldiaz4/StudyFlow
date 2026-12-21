using Microsoft.Maui.Handlers;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// El <c>CheckBox</c> de WinUI reserva 120 px de ancho mínimo para un texto que MAUI no usa, así que la etiqueta de al
/// lado quedaba lejos de la casilla (p. ej. en «Nuevo reto»). Sin ese mínimo ocupa solo la casilla, como en Android e iOS.
/// </summary>
public static class CheckBoxHandlers
{
    public static void RemoveMinWidth() =>
        CheckBoxHandler.Mapper.AppendToMapping("NoMinWidth", (handler, _) => handler.PlatformView.MinWidth = 0);
}
