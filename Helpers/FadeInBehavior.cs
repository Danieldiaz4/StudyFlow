namespace StudyFlow.Helpers;

/// <summary>
/// Aparición suave: al cargarse el elemento, Opacity 0 → 1 y un ligero desplazamiento hacia arriba.
/// Se usa en el contenido raíz de cada página; cada elemento necesita su propia instancia.
/// Solo se anima la primera carga: al cambiar de pestaña, unas plataformas descargan la vista y otras no.
/// Con «reducir movimiento» (<see cref="Motion.IsReduced"/>) no se anima: el contenido aparece en su estado final.
/// </summary>
public sealed class FadeInBehavior : Behavior<VisualElement>
{
    /// <summary>Duración en milisegundos.</summary>
    public uint Duration { get; set; } = MotionPolicy.EntranceMs;

    /// <summary>Desplazamiento inicial hacia abajo, en unidades independientes del dispositivo.</summary>
    public double Offset { get; set; } = 8;

    protected override void OnAttachedTo(VisualElement bindable)
    {
        base.OnAttachedTo(bindable);
        // No se oculta aquí: si Loaded no llegara, la página quedaría vacía. Loaded se dispara
        // antes del primer dibujado, así que AnimateAsync oculta el elemento a tiempo.
        bindable.Loaded += OnLoaded;
        bindable.Unloaded += OnUnloaded;
    }

    protected override void OnDetachingFrom(VisualElement bindable)
    {
        bindable.Loaded -= OnLoaded;
        bindable.Unloaded -= OnUnloaded;
        bindable.CancelAnimations();
        ShowFinal(bindable);
        base.OnDetachingFrom(bindable);
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement element) return;
        element.Loaded -= OnLoaded;
        if (!MotionPolicy.ShouldAnimate(Motion.IsReduced))
        {
            ShowFinal(element);
            return;
        }
        try
        {
            await AnimateAsync(element);
        }
        catch (Exception)
        {
            // Si la animación no puede ejecutarse, el contenido se muestra sin ella.
            ShowFinal(element);
        }
    }

    private Task AnimateAsync(VisualElement element)
    {
        element.CancelAnimations();
        element.Opacity = 0;
        element.TranslationY = Offset;
        return Task.WhenAll(
            element.FadeToAsync(1, Duration, Easing.CubicOut),
            element.TranslateToAsync(0, 0, Duration, Easing.CubicOut));
    }

    // Si se descarga a mitad de la animación, se deja en su estado final.
    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement element) return;
        element.CancelAnimations();
        ShowFinal(element);
    }

    private static void ShowFinal(VisualElement element)
    {
        element.Opacity = 1;
        element.TranslationY = 0;
    }
}
