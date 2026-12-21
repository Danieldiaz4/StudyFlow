namespace StudyFlow.Helpers;

/// <summary>
/// Anillo de progreso (pista + arco con extremos redondeados) que empieza arriba y avanza en el sentido del reloj.
/// El contenido del centro se coloca encima con un <c>Grid</c>.
/// Con <see cref="AnimateChanges"/>, una subida de <see cref="Progress"/> se celebra (design-system §13): el arco avanza
/// del valor anterior al nuevo en <see cref="MotionPolicy.CelebrationMs"/>. Sin ella, con «reducir movimiento», al bajar o
/// sin estar en pantalla, se dibuja el valor directamente.
/// </summary>
public class ProgressRingView : GraphicsView, IDrawable
{
    private const string AnimationName = nameof(ProgressRingView);

    public static readonly BindableProperty ProgressProperty = BindableProperty.Create(
        nameof(Progress), typeof(double), typeof(ProgressRingView), 0d, propertyChanged: OnProgressChanged);
    public static readonly BindableProperty AnimateChangesProperty = BindableProperty.Create(
        nameof(AnimateChanges), typeof(bool), typeof(ProgressRingView), false);
    public static readonly BindableProperty ThicknessProperty = BindableProperty.Create(
        nameof(Thickness), typeof(float), typeof(ProgressRingView), 12f, propertyChanged: Redraw);
    public static readonly BindableProperty TrackColorProperty = BindableProperty.Create(
        nameof(TrackColor), typeof(Color), typeof(ProgressRingView), Colors.LightGray, propertyChanged: Redraw);
    public static readonly BindableProperty ProgressColorProperty = BindableProperty.Create(
        nameof(ProgressColor), typeof(Color), typeof(ProgressRingView), Colors.Black, propertyChanged: Redraw);

    // Valor que se dibuja: Progress, o el intermedio mientras se anima una subida.
    private double _drawnProgress;

    public ProgressRingView()
    {
        Drawable = this;
        InputTransparent = true;
    }

    /// <summary>De 0 a 1.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    /// <summary>Si las subidas de <see cref="Progress"/> se animan (p. ej. después de la primera carga).</summary>
    public bool AnimateChanges { get => (bool)GetValue(AnimateChangesProperty); set => SetValue(AnimateChangesProperty, value); }
    public float Thickness { get => (float)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public Color TrackColor { get => (Color)GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }
    public Color ProgressColor { get => (Color)GetValue(ProgressColorProperty); set => SetValue(ProgressColorProperty, value); }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) => ((GraphicsView)bindable).Invalidate();

    private static void OnProgressChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var ring = (ProgressRingView)bindable;
        // Otro valor a mitad de la animación: se sigue desde lo que ya se ve.
        var from = Math.Clamp(ring._drawnProgress, 0, 1);
        var to = Math.Clamp((double)newValue, 0, 1);
        ring.StopAnimation();
        if (!ring.IsLoaded || !MotionPolicy.ShouldCelebrateIncrease(ring.AnimateChanges, Motion.IsReduced, from, to))
        {
            ring.ShowProgress(to);
            return;
        }
        // Solo mientras anima: al descargarse a mitad, se corta en el valor final.
        ring.Unloaded += OnUnloadedWhileAnimating;
        ring.Animate(AnimationName, ring.ShowProgress, from, to, length: MotionPolicy.CelebrationMs, easing: Easing.CubicOut,
            finished: (_, _) =>
            {
                ring.Unloaded -= OnUnloadedWhileAnimating;
                ring.ShowProgress(ring.Progress);
            });
    }

    private static void OnUnloadedWhileAnimating(object? sender, EventArgs e)
    {
        if (sender is not ProgressRingView ring) return;
        ring.StopAnimation();
        ring.ShowProgress(ring.Progress);
    }

    private void StopAnimation()
    {
        Unloaded -= OnUnloadedWhileAnimating;
        this.AbortAnimation(AnimationName);
    }

    private void ShowProgress(double value)
    {
        _drawnProgress = value;
        Invalidate();
    }

    public void Draw(ICanvas canvas, RectF rect)
    {
        var size = Math.Min(rect.Width, rect.Height) - Thickness;
        if (size <= 0) return;
        var x = rect.Center.X - size / 2;
        var y = rect.Center.Y - size / 2;

        canvas.StrokeSize = Thickness;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeColor = TrackColor;
        canvas.DrawEllipse(x, y, size, size);

        var progress = (float)Math.Clamp(_drawnProgress, 0, 1);
        if (progress <= 0) return;
        canvas.StrokeColor = ProgressColor;
        if (progress >= 1)
        {
            canvas.DrawEllipse(x, y, size, size);
            return;
        }
        // Ángulos de Microsoft.Maui.Graphics: en grados, 0° a las 3 y positivos en sentido antihorario; arriba es 90°.
        // Las tres plataformas dan el mismo resultado en pantalla (código de dotnet/maui, rama release/10.0.1xx):
        // - Android niega el ángulo inicial y usa un barrido positivo, que en Android.Graphics.Canvas es horario.
        // - iOS niega los ángulos y pasa !clockwise a CGContext.AddArc; en el contexto de UIKit (eje Y hacia abajo)
        //   eso se ve en sentido horario.
        // - Windows calcula los extremos con el ángulo negado y usa CanvasSweepDirection.Clockwise (Win2D).
        // El barrido mínimo de 1° evita que, por redondeo, el final quede justo antes del inicio: iOS lo pintaría
        // como una vuelta casi completa.
        var sweep = Math.Max(1f, 360 * progress);
        canvas.DrawArc(x, y, size, size, 90, 90 - sweep, clockwise: true, closed: false);
    }
}
