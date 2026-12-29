using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        // En Windows, la semana planificada sustituye al contenido de móvil antes de que tenga controles nativos.
        if (viewModel.WeekPlan is not null)
        {
            Column.Clear();
            Column.Add(new TodayWeekView());
        }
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
}
