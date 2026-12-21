namespace StudyFlow.Helpers;

/// <summary>
/// Línea horizontal discontinua a lo ancho de la vista (p. ej. la meta diaria del gráfico de Progreso). Se dibuja con
/// <see cref="GraphicsView"/> porque una forma <c>Line</c> no se estira al ancho disponible.
/// </summary>
public class DashedLineView : GraphicsView, IDrawable
{
    public static readonly BindableProperty LineColorProperty = BindableProperty.Create(
        nameof(LineColor), typeof(Color), typeof(DashedLineView), Colors.Gray, propertyChanged: Redraw);
    public static readonly BindableProperty ThicknessProperty = BindableProperty.Create(
        nameof(Thickness), typeof(float), typeof(DashedLineView), 2f, propertyChanged: Redraw);

    public DashedLineView()
    {
        Drawable = this;
        HeightRequest = 2;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    public Color LineColor { get => (Color)GetValue(LineColorProperty); set => SetValue(LineColorProperty, value); }
    public float Thickness { get => (float)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) => ((GraphicsView)bindable).Invalidate();

    // Sobre el tamaño de la vista y no sobre el rectángulo sucio, como ProgressBarView (en Windows puede ser menor).
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var width = (float)Width;
        var height = (float)Height;
        if (width <= 0 || height <= 0) return;
        canvas.StrokeColor = LineColor;
        canvas.StrokeSize = Thickness;
        canvas.StrokeDashPattern = [3, 2];
        var y = height / 2;
        canvas.DrawLine(0, y, width, y);
    }
}
