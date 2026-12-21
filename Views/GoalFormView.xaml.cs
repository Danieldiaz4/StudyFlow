namespace StudyFlow.Views;

/// <summary>Formulario «Nuevo objetivo» de Plan. Sin lógica: usa el <c>StudyPlanViewModel</c> heredado de la página.</summary>
public partial class GoalFormView : ContentView
{
    public GoalFormView() => InitializeComponent();

    /// <summary>La bienvenida incluye sus propias acciones para avanzar o saltar el paso.</summary>
    public bool ShowActions { get => Actions.IsVisible; set => Actions.IsVisible = value; }

    /// <summary>Lleva el foco al primer campo (Tema). Solo de vista: lo pide la página al abrir el formulario.</summary>
    public void FocusFirstField() => TopicEntry.Focus();
}
