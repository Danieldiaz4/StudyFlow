namespace StudyFlow.Helpers;

/// <summary>
/// Barra de progreso con extremos redondeados (pista Track + relleno). Se dibuja con <see cref="GraphicsView"/>
/// porque <c>ProgressBar</c> no permite el color de la pista ni el redondeo en todas las plataformas.
/// </summary>
public class ProgressBarView : GraphicsView, IDrawable
{
    public static readonly BindableProperty ProgressProperty = BindableProperty.Create(
        nameof(Progress), typeof(double), typeof(ProgressBarView), 0d, propertyChanged: Redraw);
    public static readonly BindableProperty TrackColorProperty = BindableProperty.Create(
        nameof(TrackColor), typeof(Color), typeof(ProgressBarView), Colors.LightGray, propertyChanged: Redraw);
    public static readonly BindableProperty ProgressColorProperty = BindableProperty.Create(
        nameof(ProgressColor), typeof(Color), typeof(ProgressBarView), Colors.Black, propertyChanged: Redraw);

    public ProgressBarView()
    {
        Drawable = this;
        HeightRequest = 6;
        MinimumHeightRequest = 6;
        InputTransparent = true;
    }

    /// <summary>De 0 a 1.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public Color TrackColor { get => (Color)GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }
    public Color ProgressColor { get => (Color)GetValue(ProgressColorProperty); set => SetValue(ProgressColorProperty, value); }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) => ((GraphicsView)bindable).Invalidate();

    // Se dibuja sobre el tamaño de la vista y no sobre el rectángulo sucio: en Windows este puede ser más bajo
    // que la vista y la barra salía más fina de 6 px.
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var rect = new RectF(0, 0, (float)Width, (float)Height);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var radius = rect.Height / 2;
        canvas.FillColor = TrackColor;
        canvas.FillRoundedRectangle(rect, radius);
        var progress = (float)Math.Clamp(Progress, 0, 1);
        if (progress <= 0) return;
        // Mínimo del alto de la barra, para que un progreso pequeño se vea como un punto y no desaparezca.
        var width = Math.Max(rect.Height, rect.Width * progress);
        canvas.FillColor = ProgressColor;
        canvas.FillRoundedRectangle(rect.X, rect.Y, width, rect.Height, radius);
    }
}
