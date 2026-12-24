namespace StudyFlow.Helpers;

/// <summary>
/// Glifos de Material Symbols Rounded (docs/design-system.md §4), para usar con <c>{x:Static}</c>.
/// Las fuentes de Resources/Fonts son subconjuntos con solo estos iconos: para añadir uno, vuelve a generar
/// los dos TTF (contorno y relleno) en Google Fonts con <c>icon_names</c>. Se usan los códigos que existen en las dos.
/// </summary>
public static class Icons
{
    /// <summary>Alias de la fuente de contorno (FILL 0).</summary>
    public const string OutlineFont = "IconsOutline";
    /// <summary>Alias de la fuente con relleno (FILL 1).</summary>
    public const string FilledFont = "IconsFilled";

    public const string Home = "";
    public const string Checklist = "";
    public const string BarChart = "";
    public const string Schedule = "";
    public const string Fire = "";
    public const string Notifications = "";
    public const string PlayArrow = "";
    public const string Pause = "";
    public const string Stop = "";
    public const string Add = "";
    public const string ArrowBack = "";
    public const string ExpandMore = "";
    public const string ExpandLess = "";
    public const string Edit = "";
    public const string Check = "";
    public const string Archive = "";
    public const string Unarchive = "";
    public const string Timer = "";
    public const string Flag = "";

    // Prioridad
    public const string PriorityLow = "";
    public const string PriorityMedium = "";
    public const string PriorityHigh = "";

    // Estado
    public const string StatusTodo = "";
    public const string StatusInProgress = "";
    public const string StatusDone = "";
    public const string StatusArchived = Archive;

    /// <summary>
    /// «Más acciones» (tres puntos). No está en el subconjunto de Material Symbols: son tres viñetas (U+2022) de
    /// Open Sans, que se usan con la fuente de texto (estilo <c>MoreActionsButton</c>), no con <see cref="OutlineFont"/>.
    /// </summary>
    public const string MoreDots = "•••";

    /// <summary>Aspa de «quitar» (U+00D7) de Open Sans: tampoco está en el subconjunto de Material Symbols.</summary>
    public const string CloseMark = "×";
}
