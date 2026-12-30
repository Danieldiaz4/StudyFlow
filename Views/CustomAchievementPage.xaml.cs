using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class CustomAchievementPage : ContentPage
{
    private readonly CustomAchievementViewModel _viewModel;

    public CustomAchievementPage(CustomAchievementViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _viewModel.InitializeAsync();
    }
}
