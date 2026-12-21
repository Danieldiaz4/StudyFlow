using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class PrivacyPage : ContentPage
{
    private readonly PrivacyViewModel _viewModel;

    public PrivacyPage(PrivacyViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Deja de escuchar los cambios de cuenta, cancela la petición en curso y borra la contraseña al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
