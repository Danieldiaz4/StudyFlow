using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class AccountPage : ContentPage
{
    private readonly AccountViewModel _viewModel;

    public AccountPage(AccountViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    // Cancela la petición en curso y borra la contraseña al salir de la página. MAUI solo lo llama al navegar (o al
    // destruirse la ventana), no al pasar la app a segundo plano: copiar la contraseña de un gestor no la borra.
    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }
}
