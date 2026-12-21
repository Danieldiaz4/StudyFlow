using StudyFlow.ViewModel;

namespace StudyFlow.Views;

public partial class StudyPlanPage : ContentPage
{
    private readonly StudyPlanViewModel _viewModel;

    public StudyPlanPage(StudyPlanViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.NewGoalFormRequested -= OnNewGoalFormRequested;
        _viewModel.NewGoalFormRequested += OnNewGoalFormRequested;
        await _viewModel.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        _viewModel.NewGoalFormRequested -= OnNewGoalFormRequested;
        _viewModel.Suspend();
        base.OnDisappearing();
    }

    // Reenvía el ancho de la ventana (lista y detalle en Expandido); el ViewModel decide qué hacer.
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        _viewModel.SetWindowWidth(Window?.Width ?? width);
    }

    // Tiempo para que el formulario recién hecho visible tenga vista nativa: WinUI ignora Focus() en un control que aún
    // no se ha cargado.
    private static readonly TimeSpan FocusDelay = TimeSpan.FromMilliseconds(100);

    // Solo de vista: con el formulario ya abierto, lleva el foco a su primer campo. En la lista, primero sube hasta la
    // cabecera (el formulario plegable va en ella): con el primer objetivo al final de la pantalla, la cabecera queda
    // encima y el campo existe; al enfocarlo, la plataforma termina de traerlo a la vista.
    private void OnNewGoalFormRequested(object? sender, EventArgs e)
    {
        if (!_viewModel.IsSplitView && _viewModel.VisibleTopics.Count > 0)
            GoalList.ScrollTo(0, 0, ScrollToPosition.End, animate: false);
        Dispatcher.DispatchDelayed(FocusDelay, FocusNewGoalForm);
    }

    private void FocusNewGoalForm() => (_viewModel.IsSplitView ? DetailForm : HeaderForm).FocusFirstField();
}
