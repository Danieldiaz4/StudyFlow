namespace StudyFlow.Helpers;

/// <summary>
/// Barra segmentada de progreso de grupo (docs/design-system.md §10): un segmento por persona (retos) o por bloque (plan de
/// sala), con separación de 4. Los <see cref="DoneCount"/> primeros van en <see cref="DoneColor"/> y el resto en
/// <see cref="TrackColor"/>; el segmento <see cref="CurrentIndex"/> (−1 = ninguno) lleva un contorno de 2 en
/// <see cref="CurrentColor"/>. Es decorativa: el texto de al lado dice lo mismo («3 de 4»).
/// </summary>
public class SegmentedBarView : GraphicsView, IDrawable
{
    private const float Gap = 4;

    public static readonly BindableProperty CountProperty = BindableProperty.Create(
        nameof(Count), typeof(int), typeof(SegmentedBarView), 0, propertyChanged: Redraw);
    public static readonly BindableProperty DoneCountProperty = BindableProperty.Create(
        nameof(DoneCount), typeof(int), typeof(SegmentedBarView), 0, propertyChanged: Redraw);
    public static readonly BindableProperty CurrentIndexProperty = BindableProperty.Create(
        nameof(CurrentIndex), typeof(int), typeof(SegmentedBarView), -1, propertyChanged: Redraw);
    public static readonly BindableProperty DoneColorProperty = BindableProperty.Create(
        nameof(DoneColor), typeof(Color), typeof(SegmentedBarView), Colors.Black, propertyChanged: Redraw);
    public static readonly BindableProperty TrackColorProperty = BindableProperty.Create(
        nameof(TrackColor), typeof(Color), typeof(SegmentedBarView), Colors.LightGray, propertyChanged: Redraw);
    public static readonly BindableProperty CurrentColorProperty = BindableProperty.Create(
        nameof(CurrentColor), typeof(Color), typeof(SegmentedBarView), Colors.Orange, propertyChanged: Redraw);

    public SegmentedBarView()
    {
        Drawable = this;
        HeightRequest = 8;
        MinimumHeightRequest = 6;
        InputTransparent = true;
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public int DoneCount { get => (int)GetValue(DoneCountProperty); set => SetValue(DoneCountProperty, value); }
    public int CurrentIndex { get => (int)GetValue(CurrentIndexProperty); set => SetValue(CurrentIndexProperty, value); }
    public Color DoneColor { get => (Color)GetValue(DoneColorProperty); set => SetValue(DoneColorProperty, value); }
    public Color TrackColor { get => (Color)GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }
    public Color CurrentColor { get => (Color)GetValue(CurrentColorProperty); set => SetValue(CurrentColorProperty, value); }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) => ((GraphicsView)bindable).Invalidate();

    /// <summary>Ancho de cada segmento para un ancho total; 0 si no caben.</summary>
    public static float SegmentWidth(float totalWidth, int count) =>
        count <= 0 ? 0 : Math.Max(0, (totalWidth - Gap * (count - 1)) / count);

    // Sobre el tamaño de la vista y no sobre el rectángulo sucio (mismo motivo que ProgressBarView).
    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        var count = Count;
        var width = SegmentWidth((float)Width, count);
        var height = (float)Height;
        if (width <= 0 || height <= 0) return;
        var radius = height / 2;
        var done = Math.Clamp(DoneCount, 0, count);
        for (var i = 0; i < count; i++)
        {
            var x = i * (width + Gap);
            canvas.FillColor = i < done ? DoneColor : TrackColor;
            canvas.FillRoundedRectangle(x, 0, width, height, radius);
            if (i != CurrentIndex) continue;
            canvas.StrokeColor = CurrentColor;
            canvas.StrokeSize = 2;
            canvas.DrawRoundedRectangle(x + 1, 1, width - 2, height - 2, Math.Max(0, radius - 1));
        }
    }
}
