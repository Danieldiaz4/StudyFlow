using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class RoomPage : ContentPage
{
    private readonly RoomViewModel _viewModel;
    private Window? _window;

    public RoomPage(RoomViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    // Reenvío del ciclo de vida: la sala se consulta solo con la página visible y la app en primer plano.
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        StopListeningToWindow();
        _window = Window ?? Application.Current?.Windows.FirstOrDefault();
        if (_window is not null)
        {
            _window.Stopped += OnWindowStopped;
            _window.Resumed += OnWindowResumed;
        }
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
        if (_window is not null)
        {
            _window.Stopped -= OnWindowStopped;
            _window.Resumed -= OnWindowResumed;
        }
        _window = null;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => _viewModel.EnterBackground();

    private async void OnWindowResumed(object? sender, EventArgs e) => await _viewModel.ReturnToForegroundAsync();
}
