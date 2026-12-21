using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class PasswordResetPage : ContentPage
{
    private readonly PasswordResetViewModel _viewModel;

    public PasswordResetPage(PasswordResetViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Cancela la petición en curso, borra la contraseña nueva y libera el temporizador del reenvío al salir de la página.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
