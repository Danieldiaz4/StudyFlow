namespace StudyFlow.Helpers;

/// <summary>
/// Behavior con propiedades enlazables: MAUI no hereda el <c>BindingContext</c> a los behaviors, así que se copia el del
/// elemento y se sigue mientras está enganchado. Cada elemento necesita su propia instancia.
/// </summary>
public abstract class BindingContextBehavior<T> : Behavior<T> where T : VisualElement
{
    protected T? AssociatedObject { get; private set; }

    protected override void OnAttachedTo(T bindable)
    {
        base.OnAttachedTo(bindable);
        AssociatedObject = bindable;
        BindingContext = bindable.BindingContext;
        bindable.BindingContextChanged += OnElementBindingContextChanged;
    }

    protected override void OnDetachingFrom(T bindable)
    {
        bindable.BindingContextChanged -= OnElementBindingContextChanged;
        // Primero se suelta el elemento: los cambios de valor al quitar el contexto ya no lo tocan.
        AssociatedObject = null;
        BindingContext = null;
        base.OnDetachingFrom(bindable);
    }

    private void OnElementBindingContextChanged(object? sender, EventArgs e)
    {
        if (sender is BindableObject element) BindingContext = element.BindingContext;
    }

    /// <summary>Solo se anima un elemento en pantalla: sin cargar, no hay gestor de animaciones.</summary>
    protected static bool CanAnimate(VisualElement element) => element.IsLoaded && element.IsVisible;
}
