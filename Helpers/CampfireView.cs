namespace StudyFlow.Helpers;

/// <summary>
/// Hoguera del modo enfoque. El fuego se simula (<see cref="FireSimulation"/>) sobre una escena pintada una vez
/// (<see cref="CampfireScene"/>); la dibuja <c>Platforms/Windows/Helpers/CampfireHandler</c>, donde se ofrece la vista. Solo se
/// anima en pantalla y con la ventana sin minimizar; con «reducir movimiento» se queda fija, salvo que la persona pida animarla.
/// </summary>
public sealed class CampfireView : View
{
    public static readonly BindableProperty IsBurningProperty = BindableProperty.Create(
        nameof(IsBurning), typeof(bool), typeof(CampfireView), true);

    public static readonly BindableProperty IgnoresReducedMotionProperty = BindableProperty.Create(
        nameof(IgnoresReducedMotion), typeof(bool), typeof(CampfireView), false);

    public static readonly BindableProperty IsOnScreenProperty = BindableProperty.Create(
        nameof(IsOnScreen), typeof(bool), typeof(CampfireView), false);

    private Window? _window;

    public CampfireView()
    {
        InputTransparent = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Fuego vivo; si no, brasas (sesión en pausa).</summary>
    public bool IsBurning { get => (bool)GetValue(IsBurningProperty); set => SetValue(IsBurningProperty, value); }

    /// <summary>La persona ha pedido ver el fuego en movimiento aunque el sistema reduzca las animaciones.</summary>
    public bool IgnoresReducedMotion { get => (bool)GetValue(IgnoresReducedMotionProperty); set => SetValue(IgnoresReducedMotionProperty, value); }

    /// <summary>Cargada y con la ventana sin minimizar.</summary>
    public bool IsOnScreen { get => (bool)GetValue(IsOnScreenProperty); private set => SetValue(IsOnScreenProperty, value); }

    public bool ShouldAnimate => IgnoresReducedMotion || MotionPolicy.ShouldAnimate(Motion.IsReduced);

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_window is null && Window is { } window)
        {
            _window = window;
            _window.Stopped += OnWindowStopped;
            _window.Resumed += OnWindowResumed;
        }
        IsOnScreen = true;
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        IsOnScreen = false;
        if (_window is null) return;
        _window.Stopped -= OnWindowStopped;
        _window.Resumed -= OnWindowResumed;
        _window = null;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => IsOnScreen = false;

    private void OnWindowResumed(object? sender, EventArgs e) => IsOnScreen = true;
}
