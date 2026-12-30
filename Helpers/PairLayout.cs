using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Dos hijos en una línea, el segundo a la derecha, si caben con su texto entero; si no, uno encima del otro a todo el ancho.
/// Con <see cref="FirstMinWidth"/>, varias filas seguidas cambian a la vez aunque sus títulos midan distinto.
/// </summary>
public sealed class PairLayout : Layout
{
    /// <summary>Ancho mínimo que se reserva al primero.</summary>
    public double FirstMinWidth { get; set; }
    public double ColumnSpacing { get; set; } = 12;
    public double RowSpacing { get; set; } = 4;

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    private sealed class Manager(PairLayout layout) : ILayoutManager
    {
        private bool _isStacked;

        public Size Measure(double widthConstraint, double heightConstraint)
        {
            if (layout.Count < 2) return layout.Count == 0 ? Size.Zero : layout[0].Measure(widthConstraint, heightConstraint);
            var first = layout[0].Measure(double.PositiveInfinity, double.PositiveInfinity);
            var second = layout[1].Measure(double.PositiveInfinity, double.PositiveInfinity);
            var line = Math.Max(first.Width, layout.FirstMinWidth) + layout.ColumnSpacing + second.Width;
            _isStacked = line > widthConstraint;
            if (!_isStacked)
                return new Size(double.IsFinite(widthConstraint) ? widthConstraint : line, Math.Max(first.Height, second.Height));
            first = layout[0].Measure(widthConstraint, double.PositiveInfinity);
            second = layout[1].Measure(widthConstraint, double.PositiveInfinity);
            return new Size(widthConstraint, first.Height + layout.RowSpacing + second.Height);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            if (layout.Count == 0) return bounds.Size;
            var first = layout[0].DesiredSize;
            if (layout.Count == 1) layout[0].Arrange(bounds);
            else if (_isStacked)
            {
                layout[0].Arrange(new Rect(bounds.X, bounds.Y, bounds.Width, first.Height));
                layout[1].Arrange(new Rect(bounds.X, bounds.Y + first.Height + layout.RowSpacing, bounds.Width, layout[1].DesiredSize.Height));
            }
            else
            {
                var width = Math.Min(layout[1].DesiredSize.Width, bounds.Width);
                layout[0].Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width - width - layout.ColumnSpacing), bounds.Height));
                layout[1].Arrange(new Rect(bounds.Right - width, bounds.Y, width, bounds.Height));
            }
            return bounds.Size;
        }
    }
}
