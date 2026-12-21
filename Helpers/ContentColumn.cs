using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Columna de contenido centrada con ancho máximo (680 por defecto, docs/design-system.md §7). Ocupa todo el ancho
/// disponible y coloca su contenido centrado y sin pasar del máximo, así que también sirve como raíz de las plantillas
/// de un <see cref="CollectionView"/> (la lista sigue a ancho completo y la rueda del ratón funciona en toda la ventana).
/// En el móvil no cambia nada porque la pantalla ya es más estrecha. El <c>Padding</c> queda fuera del ancho máximo.
/// <list type="bullet">
/// <item>Estilo <c>ScreenColumn</c> (680): formularios y páginas de detalle, donde una línea larga cuesta de leer.</item>
/// <item>Estilo <c>WideScreenColumn</c> (§9): pantallas con tarjetas o panel lateral; crece con la ventana a 840
/// (Medio, ≥ <see cref="AdaptiveBreakpoints.Medium"/>) y 1200 (Expandido, ≥ <see cref="AdaptiveBreakpoints.Expanded"/>),
/// con margen lateral 20/24/40. Se combina con <see cref="AdaptiveColumns"/> y <see cref="SplitLayout"/>.</item>
/// </list>
/// </summary>
public class ContentColumn : Layout
{
    public static readonly BindableProperty MaxContentWidthProperty = BindableProperty.Create(
        nameof(MaxContentWidth), typeof(double), typeof(ContentColumn), 680d,
        propertyChanged: (bindable, _, _) => ((ContentColumn)bindable).InvalidateMeasure());

    public double MaxContentWidth { get => (double)GetValue(MaxContentWidthProperty); set => SetValue(MaxContentWidthProperty, value); }

    protected override ILayoutManager CreateLayoutManager() => new ContentColumnManager(this);

    private sealed class ContentColumnManager(ContentColumn column) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var padding = column.Padding;
            var contentWidth = Math.Min(Math.Max(0, widthConstraint - padding.HorizontalThickness), column.MaxContentWidth);
            var contentHeight = 0d;
            foreach (var child in column)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                var size = child.Measure(contentWidth, heightConstraint - padding.VerticalThickness);
                contentHeight = Math.Max(contentHeight, size.Height);
            }
            var width = double.IsFinite(widthConstraint) ? widthConstraint : contentWidth + padding.HorizontalThickness;
            return new Size(width, contentHeight + padding.VerticalThickness);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var padding = column.Padding;
            var available = Math.Max(0, bounds.Width - padding.HorizontalThickness);
            var contentWidth = Math.Min(available, column.MaxContentWidth);
            var x = bounds.X + padding.Left + (available - contentWidth) / 2;
            var content = new Rect(x, bounds.Y + padding.Top, contentWidth, Math.Max(0, bounds.Height - padding.VerticalThickness));
            foreach (var child in column)
            {
                if (child.Visibility != Visibility.Collapsed) child.Arrange(content);
            }
            return bounds.Size;
        }
    }
}
