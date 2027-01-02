using StudyFlow.Helpers;
using StudyFlow.Services;
using StudyFlow.ViewModel;
using StudyFlow.Views;

namespace StudyFlow;

// Shell conserva una pila de navegación por pestaña, así que una SessionPage puede seguir abierta en otra pestaña.
// No se cierra mientras está oculta: en Windows, navegar en una pestaña oculta deja la navegación pendiente y, al volver
// a ella, Shell lanza «Pending Navigations still processing» y cierra la app. SessionViewModel se mantiene al día
// escuchando a StudySessionService.
public partial class AppShell : Shell
{
    // Anchos del menú lateral en escritorio (docs/design-system.md §5).
    private const double ExpandedFlyoutWidth = 232;
    private const double CompactFlyoutWidth = 72;
    // Icono de Juntos (imagen: el subconjunto de Material Symbols no tiene «group»).
    private const string TogetherIcon = "tab_together.png";
    private const string TogetherIconFilled = "tab_together_filled.png";

    /// <summary>Menú lateral con texto (ventana Expandida) o solo con iconos. Solo cambia en escritorio.</summary>
    public static readonly BindableProperty IsFlyoutExpandedProperty = BindableProperty.Create(
        nameof(IsFlyoutExpanded), typeof(bool), typeof(AppShell), true,
        propertyChanged: (bindable, _, newValue) => ((AppShell)bindable).ApplyFlyoutWidth((bool)newValue));

    private readonly bool _isDesktop = DeviceInfo.Idiom == DeviceIdiom.Desktop;
    private readonly AppShellViewModel _viewModel;
    private Window? _window;
#if ANDROID
    private readonly Platforms.Android.Helpers.ShellMenuHandlers _menu = new();
#endif

    public bool IsFlyoutExpanded { get => (bool)GetValue(IsFlyoutExpandedProperty); private set => SetValue(IsFlyoutExpandedProperty, value); }

    public AppShell(AppShellViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        ApplyFlyoutWidth(IsFlyoutExpanded);
        // Actividad, Salas, Retos y Amigos son pestañas de Juntos (rutas de Shell): no se registran como detalle.
        Routing.RegisterRoute(StudyPlanViewModel.SessionRoute, typeof(SessionPage));
        Routing.RegisterRoute(WelcomeViewModel.Route, typeof(WelcomePage));
        Routing.RegisterRoute(RemindersViewModel.Route, typeof(RemindersPage));
        Routing.RegisterRoute(BackupViewModel.Route, typeof(BackupPage));
        Routing.RegisterRoute(ProfileViewModel.Route, typeof(ProfilePage));
        Routing.RegisterRoute(CustomAchievementViewModel.Route, typeof(CustomAchievementPage));
        Routing.RegisterRoute(AdjustTimeViewModel.Route, typeof(AdjustTimePage));
        Routing.RegisterRoute(AccountViewModel.Route, typeof(AccountPage));
        Routing.RegisterRoute(PasswordResetViewModel.Route, typeof(PasswordResetPage));
        Routing.RegisterRoute(PrivacyViewModel.Route, typeof(PrivacyPage));
        Routing.RegisterRoute(FriendProfileViewModel.Route, typeof(FriendProfilePage));
        Routing.RegisterRoute(CreateChallengeViewModel.Route, typeof(CreateChallengePage));
        Routing.RegisterRoute(ChallengeDetailViewModel.Route, typeof(ChallengeDetailPage));
        Routing.RegisterRoute(RoomViewModel.Route, typeof(RoomPage));
    }

    // Lógica de vista: el ancho del menú sigue al de la ventana. En Windows el Shell no recibe OnSizeAllocated al
    // redimensionar (prueba manual de la fase 7), así que se escucha Window.SizeChanged.
    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (_isDesktop && propertyName == nameof(Window) && !ReferenceEquals(_window, Window))
        {
            if (_window is not null) _window.SizeChanged -= OnWindowSizeChanged;
            _window = Window;
            if (_window is not null)
            {
                _window.SizeChanged += OnWindowSizeChanged;
                UpdateFlyoutExpanded(_window.Width);
            }
        }
    }

    private void OnWindowSizeChanged(object? sender, EventArgs e) => UpdateFlyoutExpanded(_window?.Width ?? -1);

    private void UpdateFlyoutExpanded(double width)
    {
        if (width > 0)
            IsFlyoutExpanded = AdaptiveBreakpoints.FromWidth(width) == WindowSizeClass.Expanded;
    }

    private void ApplyFlyoutWidth(bool expanded)
    {
        if (_isDesktop) FlyoutWidth = expanded ? ExpandedFlyoutWidth : CompactFlyoutWidth;
    }

    // Menú lateral de escritorio: Tú no se queda encima de la sección y pulsar la sección actual vuelve a su raíz
    // (AppRoutes.MenuDestination). Shell avisa de esa pulsación con origen Unknown y destino igual a la ubicación actual.
    // Se cancela y se navega después: no se puede iniciar otra navegación dentro de esta.
    protected override void OnNavigating(ShellNavigatingEventArgs args)
    {
        base.OnNavigating(args);
        if (!_isDesktop || !args.CanCancel) return;
        var current = args.Current?.Location.OriginalString;
        var target = args.Target?.Location.OriginalString;
        var fromMenu = args.Source is ShellNavigationSource.ShellItemChanged or ShellNavigationSource.ShellSectionChanged
            || (args.Source == ShellNavigationSource.Unknown && current == target);
        if (!fromMenu || AppRoutes.MenuDestination(current, target) is not { } destination) return;
        args.Cancel();
        Dispatcher.Dispatch(async () => await _viewModel.OpenSectionAsync(destination));
    }

    // Reenvío del ciclo de vida: el nombre del avatar se relee al navegar (p. ej. al volver de Cuenta). No lanza.
    protected override async void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
#if ANDROID
        _menu.SyncTabs(this);
#endif
        UpdateTabIcons();
        await _viewModel.RefreshAsync();
    }

    // Pestaña activa con el icono relleno y el resto con contorno (docs/design-system.md §5 y §7).
    // Se sustituye el ImageSource porque la barra de pestañas no redibuja cambios dentro del mismo objeto.
    // El menú lateral de escritorio no lo necesita: su plantilla cambia de fuente (o de color, en Juntos) con IsChecked.
    private void UpdateTabIcons()
    {
        if (CurrentItem is null) return;
        foreach (var section in CurrentItem.Items)
        {
            var isActive = section == CurrentItem.CurrentItem;
            if (section == TogetherTab)
            {
                var file = isActive ? TogetherIconFilled : TogetherIcon;
                if (TogetherTab.Icon is not FileImageSource { File: var current } || current != file)
                    TogetherTab.Icon = ImageSource.FromFile(file);
                continue;
            }
            if (section.CurrentItem is not { Icon: FontImageSource icon } content) continue;
            var font = isActive ? Icons.FilledFont : Icons.OutlineFont;
            if (icon.FontFamily == font) continue;
            content.Icon = new FontImageSource { FontFamily = font, Glyph = icon.Glyph, Size = icon.Size, Color = icon.Color };
        }
    }
}
