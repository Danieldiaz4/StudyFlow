using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class ChallengesPage : ContentPage
{
    private readonly ChallengesViewModel _viewModel;

    public ChallengesPage(ChallengesViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Reenvía el ancho de la ventana (lista y detalle en Expandido); el ViewModel decide qué hacer.
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _viewModel.SetWindowWidth(Window?.Width ?? width);
    }

    // Deja de escuchar los eventos y cancela la carga en curso al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
