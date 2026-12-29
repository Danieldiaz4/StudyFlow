namespace StudyFlow.Helpers;

/// <summary>
/// Hoguera del modo enfoque (<see cref="CampfireDrawable"/>), a 12 fotogramas por segundo. Solo se anima mientras está en
/// pantalla y la ventana no está minimizada; con «reducir movimiento» se queda fija.
/// </summary>
public sealed class CampfireView : GraphicsView
{
    private const double FrameSeconds = 1d / 12;
    // Lo que tarda el fuego en bajar a brasas o en volver.
    private const float LevelSeconds = 2.5f;
    private const float EmberLevel = 0.12f;

    public static readonly BindableProperty IsBurningProperty = BindableProperty.Create(
        nameof(IsBurning), typeof(bool), typeof(CampfireView), true, propertyChanged: static (view, _, _) => ((CampfireView)view).OnBurningChanged());

    private readonly CampfireDrawable _scene = new();
    private IDispatcherTimer? _timer;
    private Window? _window;

    public CampfireView()
    {
        Drawable = _scene;
        InputTransparent = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Fuego vivo; si no, brasas (sesión en pausa).</summary>
    public bool IsBurning { get => (bool)GetValue(IsBurningProperty); set => SetValue(IsBurningProperty, value); }

    private float TargetLevel => IsBurning ? 1 : EmberLevel;

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_window is not null) return;
        _window = Window;
        if (_window is not null)
        {
            _window.Stopped += OnWindowStopped;
            _window.Resumed += OnWindowResumed;
        }
        _scene.Level = TargetLevel;
        Start();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        Stop();
        if (_window is null) return;
        _window.Stopped -= OnWindowStopped;
        _window.Resumed -= OnWindowResumed;
        _window = null;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => Stop();

    private void OnWindowResumed(object? sender, EventArgs e) => Start();

    private void OnBurningChanged()
    {
        // Sin animación, el cambio se dibuja una vez.
        if (_timer is not null) return;
        _scene.Level = TargetLevel;
        Invalidate();
    }

    private void Start()
    {
        if (_timer is not null) return;
        if (!MotionPolicy.ShouldAnimate(Motion.IsReduced))
        {
            _scene.Level = TargetLevel;
            Invalidate();
            return;
        }
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(FrameSeconds);
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (Motion.IsReduced)
        {
            Stop();
            _scene.Level = TargetLevel;
        }
        else
        {
            _scene.Time += FrameSeconds;
            var step = (float)FrameSeconds / LevelSeconds;
            _scene.Level = Math.Clamp(TargetLevel, _scene.Level - step, _scene.Level + step);
        }
        Invalidate();
    }
}
