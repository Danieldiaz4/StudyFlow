using Android.Content.Res;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// Quita el subrayado de Material de los campos: el aspecto lo da el <c>Border</c> con estilo <c>Field</c>
/// (o el fondo Surface2 del <c>TimePicker</c>), igual en todas las plataformas.
/// </summary>
public static class FieldHandlers
{
    public static void RemoveUnderline()
    {
        var transparent = ColorStateList.ValueOf(Colors.Transparent.ToPlatform());
        EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) => handler.PlatformView.BackgroundTintList = transparent);
        EditorHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) => handler.PlatformView.BackgroundTintList = transparent);
        TimePickerHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) => handler.PlatformView.BackgroundTintList = transparent);
    }
}
