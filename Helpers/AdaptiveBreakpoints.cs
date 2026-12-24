namespace StudyFlow.Helpers;

/// <summary>Clases de ancho de ventana (docs/design-system.md §9).</summary>
public enum WindowSizeClass
{
    /// <summary>Menos de 600: una columna y barra inferior.</summary>
    Compact,
    /// <summary>De 600 a 1007: tarjetas en 2 columnas y barra inferior.</summary>
    Medium,
    /// <summary>1008 o más: menú lateral, contenido y panel lateral.</summary>
    Expanded,
}

/// <summary>
/// Puntos de corte del diseño adaptativo (docs/design-system.md §9). El layout depende del ancho de la ventana,
/// no del dispositivo. En XAML, los <c>AdaptiveTrigger</c> usan los mismos valores con <c>{x:Static}</c>.
/// </summary>
public static class AdaptiveBreakpoints
{
    /// <summary>Ancho mínimo de la clase Media.</summary>
    public const double Medium = 600;

    /// <summary>Ancho mínimo de la clase Expandida.</summary>
    public const double Expanded = 1008;

    /// <summary>
    /// Tamaño mínimo de la ventana en escritorio: con el menú de iconos caben las cuatro pestañas de Juntos y, en Sesión,
    /// el cronómetro con sus botones.
    /// </summary>
    public const double MinWindowWidth = 480;
    /// <inheritdoc cref="MinWindowWidth"/>
    public const double MinWindowHeight = 480;

    /// <summary>Clase de ancho para un ancho de ventana. NaN o negativo cuenta como Compacto.</summary>
    public static WindowSizeClass FromWidth(double width) =>
        width >= Expanded ? WindowSizeClass.Expanded
        : width >= Medium ? WindowSizeClass.Medium
        : WindowSizeClass.Compact;

    /// <summary>
    /// Margen lateral del contenido para un ancho de ventana (20, 24 o 40; el de <c>WideScreenColumn</c>, §9). Lo usan
    /// las vistas que no están dentro de la columna, como el título de la barra de Shell en escritorio.
    /// </summary>
    public static double SideMargin(double width) => FromWidth(width) switch
    {
        WindowSizeClass.Expanded => 40,
        WindowSizeClass.Medium => 24,
        _ => 20,
    };
}
