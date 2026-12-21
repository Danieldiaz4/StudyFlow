using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class WelcomePage : ContentPage
{
    private readonly WelcomeViewModel _viewModel;

    public WelcomePage(WelcomeViewModel viewModel)
    {
        InitializeComponent();
#if WINDOWS
        Shell.SetFlyoutBehavior(this, FlyoutBehavior.Disabled);
#endif
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.Suspend();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        _viewModel.ExitCommand.Execute(null);
        return true;
    }
}
