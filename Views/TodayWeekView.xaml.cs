namespace StudyFlow.Views;

/// <summary>
/// Hoy en Windows: siguiente paso, meta semanal y lo planificado, en un calendario del mes o por semana. Usa el
/// <c>MainViewModel</c> de la página. Lógica de vista: crea cada vista al elegirla y recoloca la cabecera si es estrecha.
/// </summary>
public partial class TodayWeekView : ContentView
{
    /// <summary>Por debajo, el selector baja a su propia fila: con el mes y las flechas no cabe.</summary>
    private const double NarrowHeaderWidth = 620;

    // Falso hasta que el enlace diga qué vista se guardó: no se crea la que no toca.
    public static readonly BindableProperty ShowsMonthProperty = BindableProperty.Create(
        nameof(ShowsMonth), typeof(bool?), typeof(TodayWeekView), propertyChanged: static (view, _, _) => ((TodayWeekView)view).ShowPlan());

    private TodayMonthView? _month;
    private TodayWeekDaysView? _week;
    private bool? _isNarrow;

    public TodayWeekView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        ShowPlan();
    }

    public bool? ShowsMonth { get => (bool?)GetValue(ShowsMonthProperty); set => SetValue(ShowsMonthProperty, value); }

    private void ShowPlan()
    {
        // El enlace puede llegar antes de crear el resto de la vista.
        if (PlanSlot is null || ShowsMonth is not { } month) return;
        if (month && _month is null) PlanSlot.Add(_month = new TodayMonthView());
        if (!month && _week is null) PlanSlot.Add(_week = new TodayWeekDaysView());
        if (_month is not null) _month.IsVisible = month;
        if (_week is not null) _week.IsVisible = !month;
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (Width <= 0) return;
        var narrow = Width < NarrowHeaderWidth;
        if (narrow == _isNarrow) return;
        _isNarrow = narrow;
        Grid.SetRow(ViewSelector, narrow ? 1 : 0);
        Grid.SetColumn(ViewSelector, narrow ? 0 : 1);
        Grid.SetColumnSpan(ViewSelector, narrow ? 2 : 1);
        foreach (var header in PlanHeader.Children.OfType<Grid>()) Grid.SetColumnSpan(header, narrow ? 2 : 1);
        TodayButton.Padding = new Thickness(narrow ? 8 : 12, 10);
        MonthTitle.FontSize = narrow ? 16 : 20;
    }
}
