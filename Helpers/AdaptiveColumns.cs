using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Rejilla adaptativa (docs/design-system.md §9): coloca a sus hijos visibles en 1, 2 o 3 columnas según el ancho
/// disponible, en el orden en que se declaran (de izquierda a derecha y de arriba abajo). Cabe una columna más cada vez
/// que el ancho permite otra de <see cref="MinColumnWidth"/> más <see cref="ColumnSpacing"/>, hasta <see cref="MaxColumns"/>.
/// Las columnas miden lo mismo; cada fila mide lo que su hijo más alto y los hijos de la fila se estiran a esa altura.
/// El <c>Padding</c> se respeta. Para tarjetas de un panel o de un resumen; las listas que crecen siguen en
/// <see cref="CollectionView"/> (con <c>GridItemsLayout</c> si hacen falta columnas).
/// </summary>
public class AdaptiveColumns : Layout
{
    public static readonly BindableProperty MinColumnWidthProperty = BindableProperty.Create(
        nameof(MinColumnWidth), typeof(double), typeof(AdaptiveColumns), 280d, propertyChanged: Invalidate);

    public static readonly BindableProperty MaxColumnsProperty = BindableProperty.Create(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveColumns), 3, propertyChanged: Invalidate);

    public static readonly BindableProperty ColumnSpacingProperty = BindableProperty.Create(
        nameof(ColumnSpacing), typeof(double), typeof(AdaptiveColumns), 16d, propertyChanged: Invalidate);

    public static readonly BindableProperty RowSpacingProperty = BindableProperty.Create(
        nameof(RowSpacing), typeof(double), typeof(AdaptiveColumns), 16d, propertyChanged: Invalidate);

    /// <summary>Ancho mínimo de cada columna (280 por defecto).</summary>
    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }

    /// <summary>Número máximo de columnas (3 por defecto).</summary>
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    /// <summary>Separación horizontal entre columnas (16 por defecto).</summary>
    public double ColumnSpacing { get => (double)GetValue(ColumnSpacingProperty); set => SetValue(ColumnSpacingProperty, value); }

    /// <summary>Separación vertical entre filas (16 por defecto).</summary>
    public double RowSpacing { get => (double)GetValue(RowSpacingProperty); set => SetValue(RowSpacingProperty, value); }

    private static void Invalidate(BindableObject bindable, object oldValue, object newValue) =>
        ((AdaptiveColumns)bindable).InvalidateMeasure();

    /// <summary>
    /// Columnas que caben en <paramref name="availableWidth"/> (sin el padding), entre 1 y <paramref name="maxColumns"/>.
    /// Casos límite: ancho NaN, cero o negativo → 1; ancho infinito (p. ej. dentro de un scroll horizontal) →
    /// <paramref name="maxColumns"/>; <paramref name="minColumnWidth"/> NaN o &lt;= 0 → <paramref name="maxColumns"/>.
    /// Un <paramref name="maxColumns"/> menor que 1 cuenta como 1 y un espaciado negativo o NaN, como 0.
    /// </summary>
    public static int CalculateColumns(double availableWidth, double minColumnWidth, double spacing, int maxColumns)
    {
        var max = Math.Max(1, maxColumns);
        if (double.IsNaN(availableWidth) || availableWidth <= 0) return 1;
        if (double.IsPositiveInfinity(availableWidth) || double.IsNaN(minColumnWidth) || minColumnWidth <= 0) return max;

        var gap = double.IsNaN(spacing) || spacing < 0 ? 0 : spacing;
        // n columnas caben si n * min + (n - 1) * gap <= ancho.
        var fits = (int)Math.Floor((availableWidth + gap) / (minColumnWidth + gap));
        return Math.Clamp(fits, 1, max);
    }

    protected override ILayoutManager CreateLayoutManager() => new AdaptiveColumnsManager(this);

    private sealed class AdaptiveColumnsManager(AdaptiveColumns layout) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var padding = layout.Padding;
            var available = Math.Max(0, widthConstraint - padding.HorizontalThickness);
            var columns = CalculateColumns(available, layout.MinColumnWidth, layout.ColumnSpacing, layout.MaxColumns);
            var spacing = Math.Max(0, layout.ColumnSpacing);
            var finite = double.IsFinite(available);
            // Con ancho infinito los hijos se miden sin límite y la columna toma el ancho del más ancho.
            var columnWidth = finite ? ColumnWidth(available, columns, spacing) : double.PositiveInfinity;

            var height = 0d;
            var widest = 0d;
            var rows = 0;
            var inRow = 0;
            var rowHeight = 0d;
            foreach (var child in layout)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                var size = child.Measure(columnWidth, double.PositiveInfinity);
                rowHeight = Math.Max(rowHeight, size.Height);
                widest = Math.Max(widest, size.Width);
                if (++inRow < columns) continue;
                height += rowHeight;
                rows++;
                inRow = 0;
                rowHeight = 0;
            }
            if (inRow > 0)
            {
                height += rowHeight;
                rows++;
            }
            if (rows > 1) height += (rows - 1) * Math.Max(0, layout.RowSpacing);

            var width = double.IsFinite(widthConstraint)
                ? widthConstraint
                : columns * widest + (columns - 1) * spacing + padding.HorizontalThickness;
            return new Size(width, height + padding.VerticalThickness);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var padding = layout.Padding;
            var available = Math.Max(0, bounds.Width - padding.HorizontalThickness);
            var columns = CalculateColumns(available, layout.MinColumnWidth, layout.ColumnSpacing, layout.MaxColumns);
            var spacing = Math.Max(0, layout.ColumnSpacing);
            var rowSpacing = Math.Max(0, layout.RowSpacing);
            var columnWidth = ColumnWidth(available, columns, spacing);

            var y = bounds.Y + padding.Top;
            var index = 0;
            while (true)
            {
                // Primera pasada: altura de la fila (la del hijo más alto); segunda: colocar los hijos estirados.
                var rowStart = index;
                var rowHeight = 0d;
                var inRow = 0;
                for (; index < layout.Count && inRow < columns; index++)
                {
                    var child = layout[index];
                    if (child.Visibility == Visibility.Collapsed) continue;
                    rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                    inRow++;
                }
                if (inRow == 0) break;

                var column = 0;
                for (var i = rowStart; i < index; i++)
                {
                    var child = layout[i];
                    if (child.Visibility == Visibility.Collapsed) continue;
                    var x = bounds.X + padding.Left + column * (columnWidth + spacing);
                    child.Arrange(new Rect(x, y, columnWidth, rowHeight));
                    column++;
                }
                y += rowHeight + rowSpacing;
            }
            return bounds.Size;
        }

        private static double ColumnWidth(double available, int columns, double spacing) =>
            Math.Max(0, (available - (columns - 1) * spacing) / columns);
    }
}
