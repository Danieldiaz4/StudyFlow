using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Fila de casillas iguales con sitio siempre para <see cref="Slots"/>, para que las de varias filas queden alineadas aunque
/// tengan distinto número. Cada casilla mide <see cref="SlotWidth"/> o menos si no caben (a 360 de ancho, unos 57).
/// </summary>
public sealed class TileRowLayout : Layout
{
    public int Slots { get; set; } = 5;
    public double SlotWidth { get; set; } = 68;

    protected override ILayoutManager CreateLayoutManager() => new Manager(this);

    private double WidthOf(double available) => Math.Min(SlotWidth, available / Slots);

    private sealed class Manager(TileRowLayout layout) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var slot = layout.WidthOf(widthConstraint);
            var height = 0d;
            foreach (var child in layout) height = Math.Max(height, child.Measure(slot, double.PositiveInfinity).Height);
            return new Size(slot * layout.Slots, height);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var slot = layout.WidthOf(bounds.Width);
            for (var i = 0; i < layout.Count; i++) layout[i].Arrange(new Rect(bounds.X + i * slot, bounds.Y, slot, bounds.Height));
            return bounds.Size;
        }
    }
}
