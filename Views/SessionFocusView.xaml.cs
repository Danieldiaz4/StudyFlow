using System.ComponentModel;
using StudyFlow.Helpers;
using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class SessionFocusView : ContentView
{
    // Alto de todo lo que no es el anillo en una columna (título, bloque, botones, salir y márgenes).
    private const double ColumnChrome = 300;
    // Modo Libre: se reserva siempre el botón «Descansar», para que pausar no cambie la forma, y el mensaje solo cuando sale.
    private const double BreakButtonHeight = 66;
    private const double BreakMessageHeight = 56;
    // Solo Windows: selector de la vista (Reloj, Negro, Hoguera) y su separación.
    private const double SceneSelectorHeight = 76;
    // Solo Windows: sonido de fondo, con su volumen, y su separación.
    private const double SoundHeight = 98;
    // Solo Windows y con un reproductor abierto: música de otra app y su separación.
    private const double MusicHeight = 66;
    // Ancho de la columna del título y los controles cuando van a la derecha del anillo.
    private const double SideColumnWidth = 360;
    // Alto que no es el anillo cuando va a la izquierda: relleno de la vista y un margen para que no toque los bordes.
    private const double SideChrome = 72;
    // Ancho que no es el anillo ni la columna derecha cuando van lado a lado: relleno de la vista y separación entre columnas.
    private const double SideGutter = 104;
    // Una columna por debajo de este diámetro pasa a lado a lado si el ancho lo permite; si no, el anillo sigue encogiendo.
    private const double MinColumnRing = 240;
    private const double MinSideRing = 160;
    private const double MaxRing = 420;
    private SessionViewModel? _session;
    private bool? _isSideBySide;

    public SessionFocusView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (BindingContext is not SessionViewModel session || _session is not null) return;
        _session = session;
        _session.PropertyChanged += OnPhaseChanged;
        _session.MusicPlayer.PropertyChanged += OnMusicPlayerChanged;
        BreakTint.Opacity = session.IsBreak ? 1 : 0;
        ApplyShape();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (_session is not null)
        {
            _session.PropertyChanged -= OnPhaseChanged;
            _session.MusicPlayer.PropertyChanged -= OnMusicPlayerChanged;
        }
        _session = null;
        BreakTint.CancelAnimations();
    }

    private async void OnPhaseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_session is null) return;
        if (e.PropertyName is nameof(SessionViewModel.IsLongElapsed) or nameof(SessionViewModel.HasBreakMessage)) ResizeClock();
        if (e.PropertyName != nameof(SessionViewModel.IsBreak)) return;
        var target = _session.IsBreak ? 1 : 0;
        BreakTint.CancelAnimations();
        if (Motion.IsReduced) BreakTint.Opacity = target;
        else await BreakTint.FadeToAsync(target, MotionPolicy.EntranceMs, Easing.CubicInOut);
    }

    // La fila de la música aparece y desaparece con el reproductor.
    private void OnMusicPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MusicPlayerModel.IsVisible)) ApplyShape();
    }

    private double ColumnHeight => ColumnChrome + (_session is { IsPomodoro: false } ? BreakButtonHeight : 0)
        + (_session is { ShowSceneSelector: true } ? SceneSelectorHeight : 0)
        + (_session is { BackgroundSound.IsSupported: true } ? SoundHeight : 0)
        + (_session is { MusicPlayer.IsVisible: true } ? MusicHeight : 0);

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        ApplyShape();
    }

    // Lógica de vista: si el alto no da para el anillo mínimo y los controles en una columna (móvil en horizontal), el
    // anillo va a la izquierda y el título y los controles a la derecha, sin tener que desplazar para pausar.
    private void ApplyShape()
    {
        if (_session is null || Width <= 0 || Height <= 0) return;
        var sideBySide = Width > Height && Height - ColumnHeight < MinColumnRing
            && Width >= MinSideRing + SideColumnWidth + SideGutter;
        if (sideBySide != _isSideBySide)
        {
            _isSideBySide = sideBySide;
            Shape.ColumnDefinitions = sideBySide
                ? [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(SideColumnWidth)]
                : [new ColumnDefinition(GridLength.Star)];
            Shape.RowDefinitions = sideBySide
                ? [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)]
                : [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)];
            Shape.MaximumWidthRequest = sideBySide ? double.PositiveInfinity : 480;
            Place(GoalLabel, row: 0, column: sideBySide ? 1 : 0);
            Place(Ring, row: sideBySide ? 0 : 1, column: 0, rowSpan: sideBySide ? 2 : 1);
            Place(Controls, row: sideBySide ? 1 : 2, column: sideBySide ? 1 : 0);
            GoalLabel.VerticalOptions = sideBySide ? LayoutOptions.End : LayoutOptions.Fill;
            Controls.VerticalOptions = sideBySide ? LayoutOptions.Start : LayoutOptions.Center;
        }
        ResizeClock();
    }

    private static void Place(View view, int row, int column, int rowSpan = 1)
    {
        Grid.SetRow(view, row);
        Grid.SetColumn(view, column);
        Grid.SetRowSpan(view, rowSpan);
    }

    private void ResizeClock()
    {
        if (_session is null || Width <= 0 || Height <= 0) return;
        var diameter = _isSideBySide == true
            ? Math.Clamp(Math.Min(Height - SideChrome, Width - SideColumnWidth - SideGutter), MinSideRing, MaxRing)
            : Math.Clamp(Math.Min(Width - 40, Height - ColumnHeight - (_session.HasBreakMessage ? BreakMessageHeight : 0)), MinSideRing, MaxRing);
        Ring.WidthRequest = Ring.HeightRequest = diameter;
        TimeLabel.FontSize = Math.Floor(diameter / (_session.IsLongElapsed ? 6.8 : 5.8));
    }
}
