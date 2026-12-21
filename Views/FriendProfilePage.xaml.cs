using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class FriendProfilePage : ContentPage
{
    private readonly FriendProfileViewModel _viewModel;

    public FriendProfilePage(FriendProfileViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Deja de escuchar los eventos de la cuenta y cancela la petición en curso al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
