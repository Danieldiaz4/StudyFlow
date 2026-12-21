using Microsoft.Maui.Layouts;

namespace StudyFlow.Helpers;

/// <summary>
/// Contenido y panel lateral (docs/design-system.md §9). El primer hijo visible es el contenido principal y el segundo,
/// el panel (normalmente un <c>VerticalStackLayout</c> con tarjetas <c>Card</c> y <c>Spacing="16"</c>); el resto se ignora.
/// <list type="bullet">
/// <item>Ventana Expandida (≥ <see cref="AdaptiveBreakpoints.Expanded"/>): lado a lado, repartiendo el ancho según
/// <see cref="MainWeight"/> y <see cref="PaneWeight"/> (3:2 por defecto) con <see cref="Spacing"/> entre ambos.</item>
/// <item>Por debajo: el panel se apila bajo el contenido, separado por <see cref="Spacing"/>.</item>
/// </list>
/// Decide con el ancho de la ventana (no del dispositivo ni de la restricción, que puede quedarse fija si la página
/// limita el ancho con <see cref="ContentColumn"/>). Si aún no hay ventana, usa el ancho disponible. Escucha
/// <c>Window.SizeChanged</c> mientras está en una ventana y se vuelve a medir al cruzar el punto de corte.
/// Uso típico dentro de una <see cref="ContentColumn"/> con el estilo <c>WideScreenColumn</c>:
/// <code>
/// &lt;helpers:SplitLayout&gt;
///     &lt;VerticalStackLayout&gt;...contenido...&lt;/VerticalStackLayout&gt;
///     &lt;VerticalStackLayout Spacing="16"&gt;...panel...&lt;/VerticalStackLayout&gt;
/// &lt;/helpers:SplitLayout&gt;
/// </code>
/// No metas listas que crecen (<see cref="CollectionView"/>) en un <c>ScrollView</c> que contenga este layout.
/// </summary>
public class SplitLayout : Layout
{
    public static readonly BindableProperty MainWeightProperty = BindableProperty.Create(
        nameof(MainWeight), typeof(double), typeof(SplitLayout), 3d, propertyChanged: Invalidate);

    public static readonly BindableProperty PaneWeightProperty = BindableProperty.Create(
        nameof(PaneWeight), typeof(double), typeof(SplitLayout), 2d, propertyChanged: Invalidate);

    public static readonly BindableProperty SpacingProperty = BindableProperty.Create(
        nameof(Spacing), typeof(double), typeof(SplitLayout), 24d, propertyChanged: Invalidate);

    private Window? _window;
    private bool _sideBySide;

    /// <summary>Peso del contenido principal lado a lado (3 por defecto).</summary>
    public double MainWeight { get => (double)GetValue(MainWeightProperty); set => SetValue(MainWeightProperty, value); }

    /// <summary>Peso del panel lateral lado a lado (2 por defecto).</summary>
    public double PaneWeight { get => (double)GetValue(PaneWeightProperty); set => SetValue(PaneWeightProperty, value); }

    /// <summary>Separación entre contenido y panel, en horizontal o en vertical (24 por defecto).</summary>
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    private static void Invalidate(BindableObject bindable, object oldValue, object newValue) =>
        ((SplitLayout)bindable).InvalidateMeasure();

    /// <summary>Lado a lado solo con ventana Expandida; sin ventana medible decide el ancho disponible.</summary>
    public static bool IsSideBySide(double windowWidth, double availableWidth) =>
        AdaptiveBreakpoints.FromWidth(windowWidth > 0 ? windowWidth : availableWidth) == WindowSizeClass.Expanded;

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName != nameof(Window) || ReferenceEquals(_window, Window)) return;

        // Cada suscripción con su desuscripción: al salir de la ventana (Window = null) se suelta la anterior.
        if (_window is not null) _window.SizeChanged -= OnWindowSizeChanged;
        _window = Window;
        if (_window is not null) _window.SizeChanged += OnWindowSizeChanged;
        InvalidateMeasure();
    }

    private void OnWindowSizeChanged(object? sender, EventArgs e)
    {
        // Solo hace falta medir de nuevo si cambia la decisión; si no, el cambio de restricción ya lo hace.
        if (IsSideBySide(_window?.Width ?? -1, Width) != _sideBySide) InvalidateMeasure();
    }

    protected override ILayoutManager CreateLayoutManager() => new SplitLayoutManager(this);

    private sealed class SplitLayoutManager(SplitLayout layout) : ILayoutManager
    {
        public Size Measure(double widthConstraint, double heightConstraint)
        {
            var padding = layout.Padding;
            var available = Math.Max(0, widthConstraint - padding.HorizontalThickness);
            var innerHeight = Math.Max(0, heightConstraint - padding.VerticalThickness);
            var (main, pane) = VisibleChildren();
            // Se reevalúa en cada Measure: el ancho de la ventana puede cambiar sin que cambie la restricción.
            layout._sideBySide = IsSideBySide(layout._window?.Width ?? -1, available);
            var spacing = Math.Max(0, layout.Spacing);

            Size content;
            if (main is null || pane is null)
            {
                var only = main ?? pane;
                content = only?.Measure(available, innerHeight) ?? Size.Zero;
            }
            else if (layout._sideBySide)
            {
                var (mainWidth, paneWidth) = Split(available, spacing);
                var mainSize = main.Measure(mainWidth, innerHeight);
                var paneSize = pane.Measure(paneWidth, innerHeight);
                content = new Size(mainSize.Width + spacing + paneSize.Width, Math.Max(mainSize.Height, paneSize.Height));
            }
            else
            {
                var mainSize = main.Measure(available, double.PositiveInfinity);
                var paneSize = pane.Measure(available, double.PositiveInfinity);
                content = new Size(Math.Max(mainSize.Width, paneSize.Width), mainSize.Height + spacing + paneSize.Height);
            }

            var width = double.IsFinite(widthConstraint) ? widthConstraint : content.Width + padding.HorizontalThickness;
            return new Size(width, content.Height + padding.VerticalThickness);
        }

        public Size ArrangeChildren(Rect bounds)
        {
            var padding = layout.Padding;
            var x = bounds.X + padding.Left;
            var y = bounds.Y + padding.Top;
            var width = Math.Max(0, bounds.Width - padding.HorizontalThickness);
            var height = Math.Max(0, bounds.Height - padding.VerticalThickness);
            var (main, pane) = VisibleChildren();
            var spacing = Math.Max(0, layout.Spacing);

            if (main is null || pane is null)
            {
                (main ?? pane)?.Arrange(new Rect(x, y, width, height));
            }
            else if (layout._sideBySide)
            {
                var (mainWidth, paneWidth) = Split(width, spacing);
                main.Arrange(new Rect(x, y, mainWidth, height));
                pane.Arrange(new Rect(x + mainWidth + spacing, y, paneWidth, height));
            }
            else
            {
                var mainHeight = main.DesiredSize.Height;
                main.Arrange(new Rect(x, y, width, mainHeight));
                pane.Arrange(new Rect(x, y + mainHeight + spacing, width, pane.DesiredSize.Height));
            }
            return bounds.Size;
        }

        private (double Main, double Pane) Split(double width, double spacing)
        {
            var mainWeight = Math.Max(0, layout.MainWeight);
            var paneWeight = Math.Max(0, layout.PaneWeight);
            var total = mainWeight + paneWeight;
            var usable = Math.Max(0, width - spacing);
            // Con ancho infinito o pesos nulos, cada parte se mide sin límite o a partes iguales.
            if (!double.IsFinite(usable)) return (usable, usable);
            var main = total > 0 ? usable * mainWeight / total : usable / 2;
            return (main, usable - main);
        }

        private (IView? Main, IView? Pane) VisibleChildren()
        {
            IView? main = null;
            foreach (var child in layout)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                if (main is null) main = child;
                else return (main, child);
            }
            return (main, null);
        }
    }
}
