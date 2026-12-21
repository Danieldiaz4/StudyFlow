using System.ComponentModel;

namespace StudyFlow.Helpers;

/// <summary>
/// Entrada de celebración (distintivo de reto cumplido, aviso de logro; design-system §13): cuando el elemento pasa a
/// visible estando ya cargado, escala de <see cref="FromScale"/> a 1 con <c>SpringOut</c> y la opacidad de 0 a 1, en
/// <see cref="MotionPolicy.CelebrationMs"/>. No se anima al cargarse (volver a la pestaña o abrir la página con el
/// elemento ya visible), sin <see cref="Animate"/> ni con «reducir movimiento»: entonces aparece directamente. Al
/// descargarse se corta en el estado final. No usar dentro de un <c>CollectionView</c>: las filas recicladas se animarían.
/// </summary>
public sealed class CelebrateInBehavior : BindingContextBehavior<VisualElement>
{
    private const string AnimationName = nameof(CelebrateInBehavior);

    /// <summary>Si la próxima aparición se celebra (p. ej. solo cuando el distintivo se consigue con la página abierta).</summary>
    public static readonly BindableProperty AnimateProperty = BindableProperty.Create(
        nameof(Animate), typeof(bool), typeof(CelebrateInBehavior), true);

    public bool Animate { get => (bool)GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }

    /// <summary>Escala inicial: 0,6 para un distintivo y 0,9 para una tarjeta.</summary>
    public double FromScale { get; set; } = 0.6;

    protected override void OnAttachedTo(VisualElement bindable)
    {
        base.OnAttachedTo(bindable);
        bindable.Unloaded += OnUnloaded;
        bindable.PropertyChanged += OnElementPropertyChanged;
    }

    protected override void OnDetachingFrom(VisualElement bindable)
    {
        bindable.Unloaded -= OnUnloaded;
        bindable.PropertyChanged -= OnElementPropertyChanged;
        Stop(bindable);
        base.OnDetachingFrom(bindable);
    }

    private void OnElementPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != VisualElement.IsVisibleProperty.PropertyName || sender is not VisualElement element) return;
        Stop(element);
        if (element.IsVisible && element.IsLoaded && Animate && MotionPolicy.ShouldAnimate(Motion.IsReduced)) Play(element);
    }

    private static void OnUnloaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) Stop(element);
    }

    private void Play(VisualElement element)
    {
        element.Scale = FromScale;
        element.Opacity = 0;
        var celebrate = new Animation
        {
            { 0, 1, new Animation(v => element.Scale = v, FromScale, 1, Easing.SpringOut) },
            // La opacidad llega antes que la escala: el rebote final ya se ve entero.
            { 0, 0.5, new Animation(v => element.Opacity = v, 0, 1, Easing.CubicOut) }
        };
        celebrate.Commit(element, AnimationName, length: MotionPolicy.CelebrationMs, finished: (_, _) => ShowFinal(element));
    }

    private static void Stop(VisualElement element)
    {
        element.AbortAnimation(AnimationName);
        ShowFinal(element);
    }

    private static void ShowFinal(VisualElement element)
    {
        element.Scale = 1;
        element.Opacity = 1;
    }
}
