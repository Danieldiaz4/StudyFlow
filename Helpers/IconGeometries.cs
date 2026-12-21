using Microsoft.Maui.Controls.Shapes;

namespace StudyFlow.Helpers;

/// <summary>
/// Iconos que no están en el subconjunto de Material Symbols (<see cref="Icons"/>), dibujados con un <c>Path</c> de
/// 24 × 24. Hoy solo Juntos; las imágenes de la barra inferior son <c>tab_together(_filled).svg</c>, con la misma forma.
/// Pendiente: regenerar los TTF con <c>group</c> y quitar esto.
/// </summary>
public static class IconGeometries
{
    private const string TogetherData =
        "M9,4 A4,4 0 1,1 9,12 A4,4 0 1,1 9,4 Z M1,19.5 V18.5 C1,15.7 4.6,14 9,14 C13.4,14 17,15.7 17,18.5 V20.5 H1 Z " +
        "M17,5.5 A3,3 0 1,1 17,11.5 A3,3 0 1,1 17,5.5 Z M18.2,14.1 C21,14.5 23,15.9 23,18 V20.5 H18.8 C18.9,20.2 19,19.9 19,19.5 V18.5 C19,16.8 18.4,15.3 18.2,14.1 Z";

    /// <summary>Una geometría nueva en cada lectura: un <c>Geometry</c> no debe compartirse entre varios <c>Path</c>.</summary>
    public static Geometry Together => (Geometry)new PathGeometryConverter().ConvertFromInvariantString(TogetherData)!;
}
