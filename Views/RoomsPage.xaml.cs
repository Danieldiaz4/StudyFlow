using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class RoomsPage : ContentPage
{
    private readonly RoomsViewModel _viewModel;

    public RoomsPage(RoomsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Deja de escuchar la sala y cancela la comprobación en curso al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
