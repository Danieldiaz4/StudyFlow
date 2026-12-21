using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class ChallengeDetailPage : ContentPage
{
    private readonly ChallengeDetailViewModel _viewModel;

    public ChallengeDetailPage(ChallengeDetailViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Deja de escuchar los eventos y cancela la carga en curso al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
