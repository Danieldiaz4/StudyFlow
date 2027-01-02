using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class AdjustTimePage : ContentPage
{
    private readonly AdjustTimeViewModel _viewModel;

    public AdjustTimePage(AdjustTimeViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Initialize();
    }
}
