using System.ComponentModel;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;
using StudyFlow.ViewModel;

namespace StudyFlow.Views;

/// <summary>
/// Vistas Negro y Hoguera del enfoque. Lógica de vista: cuándo se ven los controles. La pantalla completa y la suspensión del
/// equipo las lleva <see cref="SessionPage"/>.
/// </summary>
public partial class SessionSceneView : ContentView
{
    private static readonly TimeSpan EntryTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PointerTime = TimeSpan.FromSeconds(3);
    // Más largo: con el teclado o un lector de pantalla se tarda más en recorrer los botones.
    private static readonly TimeSpan KeyboardTime = TimeSpan.FromSeconds(10);

    private readonly bool _isBlack;
    private readonly CampfireView? _campfire;
    private SessionViewModel? _session;
    private IDispatcherTimer? _timer;
    private DateTime _hideAt;

    public SessionSceneView(FocusScene scene)
    {
        InitializeComponent();
        _isBlack = scene == FocusScene.Black;
        MonitorNote.IsVisible = _isBlack;
        Surface.AccessibleName = _isBlack ? AppResources.Focus_SceneBlackName : AppResources.Focus_SceneCampfireName;
        if (!_isBlack)
        {
            _campfire = new CampfireView();
            AutomationProperties.SetIsInAccessibleTree(_campfire, false);
            _campfire.SetBinding(CampfireView.IgnoresReducedMotionProperty, static (SessionViewModel session) => session.AnimateCampfire, BindingMode.OneWay);
            Scene.Insert(0, _campfire);
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (_session is not null || BindingContext is not SessionViewModel session) return;
        _session = session;
        _session.PropertyChanged += OnSessionChanged;
        _session.BackgroundSound.PropertyChanged += OnBackgroundSoundChanged;
        Surface.ActivityDetected += OnActivityDetected;
        _timer = Dispatcher.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += OnTimeout;
        if (_campfire is not null) _campfire.IsBurning = session.IsRunning;
        MotionButton.IsVisible = !_isBlack && Motion.IsReduced;
        Surface.TakeFocus();
        ShowControls(EntryTime);
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (_session is null) return;
        _session.PropertyChanged -= OnSessionChanged;
        _session.BackgroundSound.PropertyChanged -= OnBackgroundSoundChanged;
        _session = null;
        Surface.ActivityDetected -= OnActivityDetected;
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= OnTimeout;
            _timer = null;
        }
        Controls.CancelAnimations();
    }

    private void OnActivityDetected(object? sender, bool isKeyboard) => ShowControls(isKeyboard ? KeyboardTime : PointerTime);

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_session is null) return;
        if (e.PropertyName == nameof(SessionViewModel.IsRunning) && _campfire is not null) _campfire.IsBurning = _session.IsRunning;
        if (e.PropertyName == nameof(SessionViewModel.HasError) && _session.HasError) ShowControls(KeyboardTime);
    }

    private void OnBackgroundSoundChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackgroundSoundModel.HasProblem) && _session?.BackgroundSound.HasProblem == true) ShowControls(KeyboardTime);
        // Con las flechas del teclado no hay movimiento de ratón: los controles siguen a la vista mientras se ajusta.
        if (e.PropertyName == nameof(BackgroundSoundModel.VolumeLabel)) ShowControls(KeyboardTime);
    }

    // Un aviso más corto no recorta la espera en marcha: mover el ratón al entrar no quita los atajos antes de leerlos.
    private void ShowControls(TimeSpan duration)
    {
        if (_timer is null) return;
        var hideAt = DateTime.UtcNow + duration;
        if (hideAt > _hideAt)
        {
            _hideAt = hideAt;
            _timer.Stop();
            _timer.Interval = duration;
            _timer.Start();
        }
        Surface.IsPointerHidden = false;
        if (!Controls.InputTransparent && Controls.Opacity >= 1) return;
        Controls.InputTransparent = false;
        _ = FadeAsync(1);
    }

    private void OnTimeout(object? sender, EventArgs e)
    {
        // Ocultos no reciben el ratón ni se quedan con el foco: ningún toque ni tecla a ciegas pulsa «Finalizar».
        Controls.InputTransparent = true;
        Surface.TakeFocus();
        Surface.IsPointerHidden = _isBlack;
        _ = FadeAsync(0);
    }

    private async Task FadeAsync(double opacity)
    {
        Controls.CancelAnimations();
        if (Motion.IsReduced) Controls.Opacity = opacity;
        else await Controls.FadeToAsync(opacity, MotionPolicy.EntranceMs, Easing.CubicOut);
        // Con los controles ya fuera, los atajos no vuelven a salir.
        if (opacity == 0 && Controls.InputTransparent) Hints.IsVisible = false;
    }
}
