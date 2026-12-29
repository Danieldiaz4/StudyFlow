using StudyFlow.Helpers;

namespace StudyFlow.Views;

/// <summary>
/// Hoy en Windows: siguiente paso, meta semanal y semana planificada. Usa el <c>MainViewModel</c> de la página. Lógica de
/// vista: elige entre siete columnas y lista según el ancho y el tamaño de texto del sistema.
/// </summary>
public partial class TodayWeekView : ContentView
{
    // Borde y relleno de la tarjeta de la semana.
    private const double WeekCardChrome = 34;

    public TodayWeekView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (Width <= 0) return;
        var columns = WeekDaysLayout.FitsColumns(Width - WeekCardChrome, TextScale());
        if (columns == DaysLayout.IsColumns) return;
        DaysLayout.IsColumns = columns;
        BindableLayout.SetItemTemplate(DaysLayout, (DataTemplate)Resources[columns ? "DayColumn" : "DayRow"]);
    }

    private static double TextScale()
    {
#if WINDOWS
        return new global::Windows.UI.ViewManagement.UISettings().TextScaleFactor;
#else
        return 1;
#endif
    }
}
