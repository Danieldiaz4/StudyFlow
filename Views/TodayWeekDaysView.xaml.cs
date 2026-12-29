using StudyFlow.Helpers;

namespace StudyFlow.Views;

/// <summary>
/// Semana de Hoy en Windows. Usa el <c>MainViewModel</c> de la página. Lógica de vista: elige entre siete columnas y lista
/// según el ancho y el tamaño de texto del sistema.
/// </summary>
public partial class TodayWeekDaysView : ContentView
{
    public TodayWeekDaysView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (Width <= 0) return;
        var columns = WeekDaysLayout.FitsColumns(Width, TextScale());
        if (columns == DaysLayout.IsColumns) return;
        DaysLayout.IsColumns = columns;
        BindableLayout.SetItemTemplate(DaysLayout, (DataTemplate)Resources[columns ? "DayColumn" : "DayRow"]);
    }

    /// <summary>Tamaño de texto del sistema (1 = normal).</summary>
    internal static double TextScale()
    {
#if WINDOWS
        return new global::Windows.UI.ViewManagement.UISettings().TextScaleFactor;
#else
        return 1;
#endif
    }
}
