namespace StudyFlow.Views;

/// <summary>
/// Calendario del mes de Hoy en Windows. Usa el <c>MainViewModel</c> de la página. Lógica de vista: el detalle del día va a
/// la derecha si las celdas siguen siendo cómodas y, si no, debajo.
/// </summary>
public partial class TodayMonthView : ContentView
{
    // Deja celdas en las que caben el número y «25 min» en una línea.
    private const double SideBySideWidth = 860;
    private const double DetailWidth = 268;
    private bool _isSideBySide = true;

    public TodayMonthView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (Width <= 0) return;
        var sideBySide = Width >= SideBySideWidth * Math.Max(1, TodayWeekDaysView.TextScale());
        if (sideBySide == _isSideBySide) return;
        _isSideBySide = sideBySide;
        Root.ColumnDefinitions[1].Width = sideBySide ? DetailWidth : 0;
        Root.ColumnSpacing = sideBySide ? 24 : 0;
        Root.RowSpacing = sideBySide ? 0 : 16;
        Grid.SetColumn(Detail, sideBySide ? 1 : 0);
        Grid.SetRow(Detail, sideBySide ? 0 : 1);
    }
}
