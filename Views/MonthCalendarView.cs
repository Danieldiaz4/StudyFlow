using System.Globalization;
using System.Windows.Input;
using Microsoft.Maui.Layouts;
using StudyFlow.Resources.Strings;
using StudyFlow.ViewModel;

namespace StudyFlow.Views;

/// <summary>
/// Calendario de un mes: un solo dibujo (<see cref="MonthCalendarDrawable"/>) y, encima, un botón transparente por día, que da
/// el clic, el foco y la descripción para lectores de pantalla. Al cambiar de mes o de día elegido se redibuja; no se crea
/// ninguna vista. En Windows, Tab entra una vez en el calendario y las flechas van de un día a otro.
/// </summary>
public sealed class MonthCalendarView : Layout
{
    private const int MaxDays = MonthCalendarDrawable.Columns * 6;
    // Alto de la ventana que no son las semanas: título, márgenes, cabeceras y siguiente paso.
    private const double Chrome = 495;
    // Cada fila que se muestra fuera del calendario (otros objetivos, avisos).
    private const double ReservedRowHeight = 64;
    private const double MinRowHeight = 64, MaxRowHeight = 88, CompactRowHeight = 50;

    public static readonly BindableProperty DaysProperty = Create<IReadOnlyList<WeekPlanDay>>(nameof(Days), static view => view.OnDaysChanged());
    public static readonly BindableProperty MonthProperty = Create<DateTime>(nameof(Month), static view => view.Redraw());
    public static readonly BindableProperty SelectedDateProperty = Create<DateTime>(nameof(SelectedDate), static view => view.OnSelectedChanged());
    public static readonly BindableProperty IsDarkProperty = Create<bool>(nameof(IsDark), static view => view.Redraw());
    public static readonly BindableProperty ReservedRowsProperty = Create<int>(nameof(ReservedRows), static view => view.InvalidateMeasure());
    public static readonly BindableProperty SelectCommandProperty = Create<ICommand>(nameof(SelectCommand), static _ => { });
    public static readonly BindableProperty DayStyleProperty = Create<Style>(nameof(DayStyle), static view =>
    {
        foreach (var button in view._buttons) button.Style = view.DayStyle;
    });

    private readonly MonthCalendarDrawable _drawable = new();
    private readonly GraphicsView _surface;
    private readonly Button[] _buttons = new Button[MaxDays];
    private Window? _window;

    public MonthCalendarView()
    {
        _surface = new GraphicsView { Drawable = _drawable, InputTransparent = true };
        AutomationProperties.SetIsInAccessibleTree(_surface, false);
        Add(_surface);
        for (var i = 0; i < MaxDays; i++)
        {
            var button = _buttons[i] = new Button { IsVisible = false };
            var index = i;
            button.Clicked += (_, _) => SelectCommand?.Execute(Days[index].Date);
            SemanticProperties.SetHint(button, AppResources.Calendar_DayHint);
            Add(button);
        }
        Loaded += (_, _) => UpdateTabOrder();
    }

    public IReadOnlyList<WeekPlanDay> Days { get => (IReadOnlyList<WeekPlanDay>?)GetValue(DaysProperty) ?? []; set => SetValue(DaysProperty, value); }
    /// <summary>Día 1 del mes que se ve: los días de otros meses salen sin su hoja.</summary>
    public DateTime Month { get => (DateTime)GetValue(MonthProperty); set => SetValue(MonthProperty, value); }
    public DateTime SelectedDate { get => (DateTime)GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }
    public bool IsDark { get => (bool)GetValue(IsDarkProperty); set => SetValue(IsDarkProperty, value); }
    public int ReservedRows { get => (int)GetValue(ReservedRowsProperty); set => SetValue(ReservedRowsProperty, value); }
    /// <summary>Recibe la fecha del día elegido.</summary>
    public ICommand? SelectCommand { get => (ICommand?)GetValue(SelectCommandProperty); set => SetValue(SelectCommandProperty, value); }
    public Style? DayStyle { get => (Style?)GetValue(DayStyleProperty); set => SetValue(DayStyleProperty, value); }

    private int Rows => Days.Count / MonthCalendarDrawable.Columns;

    private static BindableProperty Create<T>(string name, Action<MonthCalendarView> changed) =>
        BindableProperty.Create(name, typeof(T), typeof(MonthCalendarView), default(T), propertyChanged: (view, _, _) => changed((MonthCalendarView)view));

    /// <summary>Alto de cada semana para que el mes llene la ventana sin celdas enormes.</summary>
    internal static double RowHeight(double windowHeight, int rows, int reservedRows, bool isCompact) => isCompact ? CompactRowHeight
        : Math.Clamp((windowHeight - Chrome - reservedRows * ReservedRowHeight) / Math.Max(1, rows), MinRowHeight, MaxRowHeight);

    private void OnDaysChanged()
    {
        for (var i = 0; i < MaxDays; i++)
        {
            var isUsed = i < Days.Count;
            if (_buttons[i].IsVisible != isUsed) _buttons[i].IsVisible = isUsed;
            if (isUsed) ToolTipProperties.SetText(_buttons[i], Days[i].BlocksSummary!);
        }
        InvalidateMeasure();
        OnSelectedChanged();
    }

    private void OnSelectedChanged()
    {
        for (var i = 0; i < Days.Count; i++)
        {
            var text = Days[i].Description;
            if (Days[i].Date == SelectedDate) text = string.Format(CultureInfo.CurrentCulture, AppResources.Calendar_Selected, text);
            if (SemanticProperties.GetDescription(_buttons[i]) != text) SemanticProperties.SetDescription(_buttons[i], text);
        }
        UpdateTabOrder();
        Redraw();
    }

    private void Redraw()
    {
        (_drawable.Days, _drawable.Month, _drawable.SelectedDate, _drawable.IsDark) = (Days, Month, SelectedDate, IsDark);
        _surface.Invalidate();
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName != nameof(Window) || ReferenceEquals(_window, Window)) return;
        if (_window is not null) _window.SizeChanged -= OnWindowSizeChanged;
        _window = Window;
        if (_window is not null) _window.SizeChanged += OnWindowSizeChanged;
        InvalidateMeasure();
    }

    private void OnWindowSizeChanged(object? sender, EventArgs e) => InvalidateMeasure();

#if WINDOWS
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement panel) return;
        panel.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
        panel.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Once;
    }
#endif

    // Tab entra por el día elegido.
    private void UpdateTabOrder()
    {
#if WINDOWS
        for (var i = 0; i < Days.Count; i++)
            if (_buttons[i].Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Control control)
                control.TabIndex = Days[i].Date == SelectedDate ? 0 : 1;
#endif
    }

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    private sealed class Manager(MonthCalendarView view) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var scale = Math.Clamp(TodayWeekDaysView.TextScale(), 1, 1.6);
            var drawable = view._drawable;
            drawable.TextScale = (float)scale;
            drawable.IsCompact = widthConstraint < MonthCalendarDrawable.CompactWidth * scale;
            drawable.RowHeight = (float)(RowHeight(view._window?.Height ?? 0, view.Rows, view.ReservedRows, drawable.IsCompact) * (1 + (scale - 1) / 2));
            var size = new Size(widthConstraint, drawable.HeaderHeight + view.Rows * drawable.RowHeight);
            view._surface.Measure(size.Width, size.Height);
            for (var i = 0; i < view.Days.Count; i++)
            {
                var cell = drawable.Cell(i, (float)widthConstraint);
                view._buttons[i].Measure(cell.Width, cell.Height);
            }
            return size;
        }

        public Size ArrangeChildren(Rect bounds)
        {
            view._surface.Arrange(bounds);
            for (var i = 0; i < view.Days.Count; i++)
            {
                var cell = view._drawable.Cell(i, (float)bounds.Width);
                view._buttons[i].Arrange(new Rect(bounds.X + cell.X, bounds.Y + cell.Y, cell.Width, cell.Height));
            }
            view._surface.Invalidate();
            return bounds.Size;
        }
    }
}
