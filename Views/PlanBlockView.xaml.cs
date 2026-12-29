namespace StudyFlow.Views;

/// <summary>Un <c>WeekPlanBlock</c> con sus opciones. Necesita un <c>MainViewModel</c> por encima.</summary>
public partial class PlanBlockView : Border
{
    public static readonly BindableProperty SpineStyleProperty = BindableProperty.Create(
        nameof(SpineStyle), typeof(Style), typeof(PlanBlockView), propertyChanged: static (view, _, _) => ((PlanBlockView)view).ApplySpineStyle());

    public PlanBlockView()
    {
        InitializeComponent();
        ApplySpineStyle();
    }

    /// <summary>Otro estilo para el lomo (un <c>BoxView</c>): el calendario le da el color del tema.</summary>
    public Style? SpineStyle { get => (Style?)GetValue(SpineStyleProperty); set => SetValue(SpineStyleProperty, value); }

    private void ApplySpineStyle()
    {
        if (Spine is not null && SpineStyle is { } style) Spine.Style = style;
    }
}
