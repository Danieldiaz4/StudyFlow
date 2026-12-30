namespace StudyFlow.Helpers;

/// <summary>
/// Al aparecer el elemento, desplaza el <see cref="ScrollView"/> que lo contiene lo justo para que se vea entero. Para lo
/// que se abre debajo de lo pulsado y puede quedar fuera de la ventana. Solo actúa una vez por elemento, y con «reducir
/// movimiento» sin animación.
/// </summary>
public sealed class ScrollIntoViewBehavior : Behavior<VisualElement>
{
    protected override void OnAttachedTo(VisualElement bindable)
    {
        base.OnAttachedTo(bindable);
        // Hasta su primera medida no hay posición a la que ir.
        bindable.SizeChanged += OnSizeChanged;
    }

    protected override void OnDetachingFrom(VisualElement bindable)
    {
        bindable.SizeChanged -= OnSizeChanged;
        base.OnDetachingFrom(bindable);
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (sender is not VisualElement { Height: > 0 } element) return;
        element.SizeChanged -= OnSizeChanged;
        // En el siguiente turno, con los contenedores y el alto del contenido ya colocados.
        element.Dispatcher.Dispatch(async () =>
        {
            try
            {
                if (FindScrollView(element) is { } scroll)
                    await scroll.ScrollToAsync(element, ScrollToPosition.MakeVisible, MotionPolicy.ShouldAnimate(Motion.IsReduced));
            }
            catch (Exception)
            {
                // Se cerró entretanto: no hay nada que enseñar.
            }
        });
    }

    private static ScrollView? FindScrollView(Element element)
    {
        for (var parent = element.Parent; parent is not null; parent = parent.Parent)
            if (parent is ScrollView scroll) return scroll;
        return null;
    }
}
