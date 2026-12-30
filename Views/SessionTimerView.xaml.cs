using System.ComponentModel;
using StudyFlow.Helpers;
using StudyFlow.ViewModel;

namespace StudyFlow.Views;

/// <summary>
/// Cronómetro y controles de Sesión. Usa el <c>SessionViewModel</c> heredado de la página. Lógica de vista: el diámetro del
/// anillo sale del tamaño de la ventana, para que Pausar y Finalizar se vean sin desplazar en una ventana baja.
/// </summary>
public partial class SessionTimerView : ContentView
{
    // Diámetro del anillo (docs/design-system.md §11): 264, o 340 con ventana Expandida; encoge hasta 148 si falta alto.
    private const double MaxRing = 264;
    private const double MaxExpandedRing = 340;
    private const double MinRing = 148;
    // Por debajo no caben las líneas secundarias dentro del anillo.
    private const double DetailedRing = 220;
    // Alto de la ventana que no es el anillo: barras, margen, tema, separaciones y botones.
    private static readonly double Chrome = DeviceInfo.Idiom == DeviceIdiom.Desktop ? 296 : 336;
    // Antes de empezar se añade el selector de modo.
    private const double ModePickerHeight = 98;
    // Libre sin límite: la línea que explica la propuesta de descanso.
    private const double FreeInfoHeight = 24;
    // Solo Windows: fila del sonido de fondo, bajo los botones.
    private const double BackgroundSoundHeight = 68;
    // Solo Windows y con un reproductor abierto: música de otra app.
    private const double MusicHeight = 68;
    // Separación entre bloques; si falta alto, se juntan antes de encoger el anillo.
    private const double SectionSpacing = 24;
    private const double TightSpacing = 12;
    private const double MaxTimeFont = 44;
    private const double MaxLongTimeFont = 36;

    public static readonly BindableProperty HasRoomForDetailsProperty = BindableProperty.Create(
        nameof(HasRoomForDetails), typeof(bool), typeof(SessionTimerView), true);

    private Window? _window;
    private SessionViewModel? _session;

    public SessionTimerView() => InitializeComponent();

    /// <summary>El anillo es lo bastante grande para mostrar los bloques completados y los minutos del objetivo.</summary>
    public bool HasRoomForDetails { get => (bool)GetValue(HasRoomForDetailsProperty); private set => SetValue(HasRoomForDetailsProperty, value); }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(Window)) Track();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        Track();
    }

    // Suscripciones solo mientras la vista está en una ventana: al salir (Window = null) se sueltan.
    private void Track()
    {
        if (!ReferenceEquals(_window, Window))
        {
            if (_window is not null) _window.SizeChanged -= OnWindowSizeChanged;
            _window = Window;
            if (_window is not null) _window.SizeChanged += OnWindowSizeChanged;
        }
        var session = Window is null ? null : BindingContext as SessionViewModel;
        if (!ReferenceEquals(_session, session))
        {
            if (_session is not null)
            {
                _session.PropertyChanged -= OnSessionChanged;
                _session.MusicPlayer.PropertyChanged -= OnMusicPlayerChanged;
            }
            _session = session;
            if (_session is not null)
            {
                _session.PropertyChanged += OnSessionChanged;
                _session.MusicPlayer.PropertyChanged += OnMusicPlayerChanged;
            }
        }
        ResizeRing();
    }

    private void OnWindowSizeChanged(object? sender, EventArgs e) => ResizeRing();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.CanChangeMode) or nameof(SessionViewModel.ShowFreeModeInfo) or nameof(SessionViewModel.IsLongElapsed)) ResizeRing();
    }

    private void OnMusicPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MusicPlayerModel.IsVisible)) ResizeRing();
    }

    private void ResizeRing()
    {
        if (_window is not { Width: > 0, Height: > 0 } window || _session is null) return;
        var max = AdaptiveBreakpoints.FromWidth(window.Width) == WindowSizeClass.Expanded ? MaxExpandedRing : MaxRing;
        var chrome = Chrome + (_session.CanChangeMode ? ModePickerHeight : 0) + (_session.ShowFreeModeInfo ? FreeInfoHeight : 0)
            + (_session.BackgroundSound.IsSupported ? BackgroundSoundHeight : 0)
            + (_session.MusicPlayer.IsVisible ? MusicHeight : 0);
        var isTight = window.Height - chrome < max;
        if (isTight) chrome -= (SectionSpacing - TightSpacing) * (_session.CanChangeMode ? 3 : 2);
        var diameter = Math.Clamp(window.Height - chrome, MinRing, max);
        Sections.Spacing = isTight ? TightSpacing : SectionSpacing;
        Ring.WidthRequest = Ring.HeightRequest = diameter;
        TimeLabel.WidthRequest = Math.Min(216, diameter - 32);
        TimeLabel.FontSize = _session.IsLongElapsed ? Math.Min(MaxLongTimeFont, diameter / 7.3) : Math.Min(MaxTimeFont, diameter / 6);
        HasRoomForDetails = diameter >= DetailedRing;
    }
}
