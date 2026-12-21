using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class RemindersPage : ContentPage
{
    private readonly RemindersViewModel _viewModel;
    private Window? _window;

    public RemindersPage(RemindersViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Reenvío del ciclo de vida: al volver de Ajustes con la página abierta se revisan los permisos.
        StopListeningToWindow();
        _window = Window ?? Application.Current?.Windows.FirstOrDefault();
        if (_window is not null) _window.Resumed += OnWindowResumed;
        await _viewModel.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        StopListeningToWindow();
        _viewModel.Suspend();
        base.OnDisappearing();
    }

    private void StopListeningToWindow()
    {
        if (_window is not null) _window.Resumed -= OnWindowResumed;
        _window = null;
    }

    private async void OnWindowResumed(object? sender, EventArgs e) => await _viewModel.RefreshPermissionsAsync();
}
