using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Los siete días de la semana planificada de Hoy (Windows): columnas de la misma altura, con la de hoy algo más ancha, o una
/// lista vertical si no caben (<see cref="IsColumns"/>, que decide la vista con <see cref="FitsColumns"/>). En columnas ocupa
/// el alto libre de la ventana, para que Hoy no deje una franja vacía con pocos bloques.
/// </summary>
public class WeekDaysLayout : Layout
{
    /// <summary>Ancho mínimo de un día en columnas con el texto a tamaño normal.</summary>
    internal const double MinColumnWidth = 112;
    /// <summary>La columna de hoy mide 1,3 veces lo que las demás.</summary>
    internal const double FeaturedWeight = 1.3;
    private const double Gap = 4;
    private const int DayCount = 7;
    // Alto de la ventana que no es la semana: barra de título, márgenes, cabecera, siguiente paso y título de la semana.
    private const double Chrome = 500;
    // Cada fila que se muestra fuera de la semana (otros objetivos, avisos).
    private const double ReservedRowHeight = 64;
    private const double MinColumnsHeight = 200;
    private const double MaxColumnsHeight = 480;

    public static readonly BindableProperty IsColumnsProperty = BindableProperty.Create(
        nameof(IsColumns), typeof(bool), typeof(WeekDaysLayout), true, propertyChanged: Invalidate);
    public static readonly BindableProperty FeaturedIndexProperty = BindableProperty.Create(
        nameof(FeaturedIndex), typeof(int), typeof(WeekDaysLayout), -1, propertyChanged: Invalidate);
    public static readonly BindableProperty ReservedRowsProperty = BindableProperty.Create(
        nameof(ReservedRows), typeof(int), typeof(WeekDaysLayout), 0, propertyChanged: Invalidate);

    private Window? _window;

    public bool IsColumns { get => (bool)GetValue(IsColumnsProperty); set => SetValue(IsColumnsProperty, value); }
    /// <summary>Posición de hoy, o -1 si no está en la semana que se ve.</summary>
    public int FeaturedIndex { get => (int)GetValue(FeaturedIndexProperty); set => SetValue(FeaturedIndexProperty, value); }
    public int ReservedRows { get => (int)GetValue(ReservedRowsProperty); set => SetValue(ReservedRowsProperty, value); }

    private static void Invalidate(BindableObject bindable, object oldValue, object newValue) =>
        ((WeekDaysLayout)bindable).InvalidateMeasure();

    /// <summary>Caben siete columnas legibles en <paramref name="width"/>, contando con el texto ampliado del sistema.</summary>
    public static bool FitsColumns(double width, double textScale) =>
        width >= MinColumnWidth * Math.Max(1, textScale) * (DayCount - 1 + FeaturedWeight) + Gap * (DayCount - 1);

    /// <summary>Alto mínimo de las columnas para llenar la ventana.</summary>
    internal static double ColumnsHeight(double windowHeight, int reservedRows) =>
        Math.Clamp(windowHeight - Chrome - reservedRows * ReservedRowHeight, MinColumnsHeight, MaxColumnsHeight);

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName != nameof(Window) || ReferenceEquals(_window, Window)) return;
        if (_window is not null) _window.SizeChanged -= OnWindowSizeChanged;
        _window = Window;
        if (_window is not null) _window.SizeChanged += OnWindowSizeChanged;
        InvalidateMeasure();
    }

    private void OnWindowSizeChanged(object? sender, EventArgs e)
    {
        if (IsColumns) InvalidateMeasure();
    }

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    private sealed class Manager(WeekDaysLayout layout) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var height = 0d;
            if (layout.IsColumns)
            {
                height = ColumnsHeight(layout._window?.Height ?? 0, layout.ReservedRows);
                for (var i = 0; i < layout.Count; i++)
                    height = Math.Max(height, layout[i].Measure(ColumnWidth(i, widthConstraint), double.PositiveInfinity).Height);
            }
            else
            {
                foreach (var child in layout) height += child.Measure(widthConstraint, double.PositiveInfinity).Height;
                height += Math.Max(0, layout.Count - 1) * Gap;
            }
            return new Size(widthConstraint, height);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var (x, y) = (bounds.X, bounds.Y);
            for (var i = 0; i < layout.Count; i++)
            {
                if (layout.IsColumns)
                {
                    var width = ColumnWidth(i, bounds.Width);
                    layout[i].Arrange(new Rect(x, bounds.Y, width, bounds.Height));
                    x += width + Gap;
                }
                else
                {
                    var height = layout[i].DesiredSize.Height;
                    layout[i].Arrange(new Rect(bounds.X, y, bounds.Width, height));
                    y += height + Gap;
                }
            }
            return bounds.Size;
        }

        private double ColumnWidth(int index, double available)
        {
            var featured = layout.FeaturedIndex is >= 0 and < DayCount;
            var weights = featured ? DayCount - 1 + FeaturedWeight : DayCount;
            var unit = Math.Max(0, available - Gap * (DayCount - 1)) / weights;
            return index == layout.FeaturedIndex ? unit * FeaturedWeight : unit;
        }
    }
}
