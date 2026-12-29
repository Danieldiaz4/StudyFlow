using System.ComponentModel;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Services;
using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class SessionPage : ContentPage
{
    private readonly SessionViewModel _viewModel;
    private readonly ILogger<SessionPage> _logger;
    private readonly IFocusScreenPlatformService _screen;
    private FocusScene? _shownScene;
    // Solo suelta lo que ella pidió: en Windows puede quedar otra página de sesión en una pestaña oculta.
    private bool _ownsFullScreen;
    private bool _ownsSystemAwake;
    private Window? _window;
    private bool _inBackground;
    private bool? _previousKeepScreenOn;
    private bool _ownsBackground;

    public SessionPage(SessionViewModel viewModel, IFocusScreenPlatformService screen, ILogger<SessionPage> logger)
    {
        InitializeComponent();
        _screen = screen;
        _logger = logger;
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _window = Window;
        if (_window is not null)
        {
            _window.Stopped += OnWindowStopped;
            _window.Resumed += OnWindowResumed;
        }
        _inBackground = false;
        _viewModel.PropertyChanged += OnSessionChanged;
        if (Application.Current is { } app) app.RequestedThemeChanged += OnThemeChanged;
        UpdateBreakTint();
        await _viewModel.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        // Sale del enfoque, y con él de la pantalla completa, mientras la página aún escucha los cambios.
        _viewModel.Suspend();
        _viewModel.PropertyChanged -= OnSessionChanged;
        if (Application.Current is { } app) app.RequestedThemeChanged -= OnThemeChanged;
        if (_window is not null)
        {
            _window.Stopped -= OnWindowStopped;
            _window.Resumed -= OnWindowResumed;
            _window = null;
        }
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_viewModel.IsFocusMode) return base.OnBackButtonPressed();
        _viewModel.ToggleFocusCommand.Execute(null);
        return true;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.IsFocusMode))
        {
#if WINDOWS
            if (_viewModel.IsFocusMode) Shell.SetFlyoutBehavior(this, FlyoutBehavior.Disabled);
            else ClearValue(Shell.FlyoutBehaviorProperty);
#endif
        }
        if (e.PropertyName is nameof(SessionViewModel.IsFocusMode) or nameof(SessionViewModel.Scene))
            UpdateFocusContent();
        if (e.PropertyName == nameof(SessionViewModel.IsBlackScreen))
            UpdateFullScreen();
        if (e.PropertyName == nameof(SessionViewModel.KeepSystemAwake))
            UpdateSystemAwake();
        if (e.PropertyName is nameof(SessionViewModel.IsFocusMode) or nameof(SessionViewModel.IsBreak))
            UpdateBreakTint();
        if (e.PropertyName == nameof(SessionViewModel.KeepScreenOn))
            UpdateDisplay();
    }

    private void UpdateFocusContent()
    {
        var scene = _viewModel.IsFocusMode ? _viewModel.Scene : (FocusScene?)null;
        if (scene == _shownScene) return;
        _shownScene = scene;
        FocusHost.Content = scene switch
        {
            null => null,
            FocusScene.Clock => new SessionFocusView(),
            { } other => new SessionSceneView(other)
        };
    }

    private void UpdateFullScreen()
    {
        if (_viewModel.IsBlackScreen == _ownsFullScreen) return;
        if (_ownsFullScreen)
        {
            _ownsFullScreen = false;
            _screen.ExitFullScreen();
            ClearValue(Shell.BackButtonBehaviorProperty);
        }
        else if (Window is { } window)
        {
            _ownsFullScreen = true;
            _screen.EnterFullScreen(window);
            // MAUI deja la flecha «Atrás» de la barra de título encima del negro.
            Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false });
        }
    }

    // Sin mirar si la ventana está minimizada, al contrario que la pantalla encendida: el tiempo y el sonido siguen.
    private void UpdateSystemAwake()
    {
        if (_viewModel.KeepSystemAwake == _ownsSystemAwake) return;
        _ownsSystemAwake = _viewModel.KeepSystemAwake;
        _screen.KeepSystemAwake(_ownsSystemAwake);
    }

    // Descanso en el enfoque: la zona de las barras del sistema (de borde a borde, Android 15+) muestra el fondo de la
    // página y no el de SessionFocusView, así que el tono también se pone aquí. Un DataTrigger o un AppThemeBinding local
    // dejaban el color del descanso (o del tema anterior) al volver al estudio o cambiar de tema en la prueba de Android:
    // se pone un color fijo, Bg o BrandSoft del tema actual, y se recalcula al cambiar el tema. Hasta el primer descanso
    // la página conserva el fondo del estilo.
    private void UpdateBreakTint()
    {
        var tinted = _viewModel.IsFocusMode && _viewModel.IsBreak;
        if (!tinted && !_ownsBackground) return;
        _ownsBackground = true;
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var key = tinted ? (dark ? "BrandSoftDark" : "BrandSoftLight") : (dark ? "BgDark" : "BgLight");
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
            BackgroundColor = color;
    }

    private void OnThemeChanged(object? sender, AppThemeChangedEventArgs e) => UpdateBreakTint();

    private void OnWindowStopped(object? sender, EventArgs e)
    {
        _inBackground = true;
        UpdateDisplay();
    }

    private void OnWindowResumed(object? sender, EventArgs e)
    {
        _inBackground = false;
        UpdateDisplay();
    }

    // MAUI exige el hilo de UI. La página solo restaura el valor si antes lo tomó en préstamo.
    private void UpdateDisplay()
    {
        var keepOn = !_inBackground && _viewModel.KeepScreenOn;
        if (keepOn == _previousKeepScreenOn.HasValue) return;
        try
        {
            var display = DeviceDisplay.Current;
            if (keepOn)
            {
                var previous = display.KeepScreenOn;
                display.KeepScreenOn = true;
                _previousKeepScreenOn = previous;
            }
            else
            {
                display.KeepScreenOn = _previousKeepScreenOn.GetValueOrDefault();
                _previousKeepScreenOn = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo actualizar la suspensión de pantalla durante el enfoque.");
        }
    }

    // Reenvía el ancho de la ventana (historial siempre desplegado en Expandido); el ViewModel decide qué hacer.
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _viewModel.SetWindowWidth(Window?.Width ?? width);
    }
}
