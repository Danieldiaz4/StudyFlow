namespace StudyFlow.Helpers;

/// <summary>
/// Estados visuales por ancho de ventana para estilos que usan varios elementos (StyleClass="ExpandedOnly" y
/// "NarrowOnly", <c>WideScreenColumn</c>…).
/// </summary>
/// <remarks>
/// Un <c>VisualStateGroupList</c> puesto con <c>Setter Property="VisualStateManager.VisualStateGroups"</c> en un
/// <c>Style</c> se clona por elemento, pero sus <c>AdaptiveTrigger</c> se comparten: cada disparador solo puede servir a
/// un elemento, así que en el resto los estados no se aplican nunca (visto en la prueba manual de la fase 7 del front-end:
/// lo marcado como NarrowOnly seguía visible en escritorio). Con <c>Setter Property="helpers:AdaptiveStates.Groups"</c>
/// el estilo da una plantilla y cada elemento recibe su copia con disparadores propios. Los <c>Setter</c> se comparten,
/// como en cualquier <c>Style</c>. Solo admite <c>AdaptiveTrigger</c>: otro disparador lanza al inflar el XAML, para que
/// el fallo se vea en desarrollo y no quede un estado que nunca se aplica.
/// </remarks>
public static class AdaptiveStates
{
    public static readonly BindableProperty GroupsProperty = BindableProperty.CreateAttached(
        "Groups", typeof(VisualStateGroupList), typeof(AdaptiveStates), null,
        propertyChanged: (bindable, _, newValue) =>
        {
            if (bindable is not VisualElement element) return;
            if (newValue is VisualStateGroupList template)
                VisualStateManager.SetVisualStateGroups(element, CloneWithOwnTriggers(template));
            else
                element.ClearValue(VisualStateManager.VisualStateGroupsProperty);
        });

    public static VisualStateGroupList GetGroups(BindableObject view) => (VisualStateGroupList)view.GetValue(GroupsProperty);

    public static void SetGroups(BindableObject view, VisualStateGroupList value) => view.SetValue(GroupsProperty, value);

    /// <summary>Copia los grupos y estados con disparadores nuevos; los setters se reutilizan.</summary>
    public static VisualStateGroupList CloneWithOwnTriggers(VisualStateGroupList template)
    {
        var groups = new VisualStateGroupList();
        foreach (var group in template)
        {
            var groupCopy = new VisualStateGroup { Name = group.Name, TargetType = group.TargetType };
            foreach (var state in group.States)
            {
                var stateCopy = new VisualState { Name = state.Name, TargetType = state.TargetType };
                foreach (var setter in state.Setters)
                    stateCopy.Setters.Add(setter);
                foreach (var trigger in state.StateTriggers)
                    stateCopy.StateTriggers.Add(CopyTrigger(trigger));
                groupCopy.States.Add(stateCopy);
            }
            groups.Add(groupCopy);
        }
        return groups;
    }

    private static StateTriggerBase CopyTrigger(StateTriggerBase trigger) => trigger switch
    {
        AdaptiveTrigger adaptive => new AdaptiveTrigger
        {
            MinWindowWidth = adaptive.MinWindowWidth,
            MinWindowHeight = adaptive.MinWindowHeight
        },
        _ => throw new NotSupportedException($"AdaptiveStates solo copia AdaptiveTrigger, no {trigger.GetType().Name}.")
    };
}
