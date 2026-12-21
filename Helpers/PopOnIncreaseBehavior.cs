namespace StudyFlow.Helpers;

/// <summary>
/// Pequeño salto al subir un valor (chip de racha, design-system §13): escala a 1,15 y vuelve con <c>SpringOut</c>
/// en <see cref="MotionPolicy.CelebrationMs"/>. Solo si <see cref="AnimateChanges"/>, el elemento está en pantalla y el
/// sistema no pide reducir el movimiento. Al descargarse se corta con la escala en 1.
/// </summary>
public sealed class PopOnIncreaseBehavior : BindingContextBehavior<VisualElement>
{
    private const string AnimationName = nameof(PopOnIncreaseBehavior);
    private const double PeakScale = 1.15;
    // Fracción de la duración que tarda en llegar al máximo; el resto vuelve a 1.
    private const double PeakAt = 0.4;

    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(int), typeof(PopOnIncreaseBehavior), 0, propertyChanged: OnValueChanged);
    public static readonly BindableProperty AnimateChangesProperty = BindableProperty.Create(
        nameof(AnimateChanges), typeof(bool), typeof(PopOnIncreaseBehavior), false);

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool AnimateChanges { get => (bool)GetValue(AnimateChangesProperty); set => SetValue(AnimateChangesProperty, value); }

    protected override void OnAttachedTo(VisualElement bindable)
    {
        base.OnAttachedTo(bindable);
        bindable.Unloaded += OnUnloaded;
    }

    protected override void OnDetachingFrom(VisualElement bindable)
    {
        bindable.Unloaded -= OnUnloaded;
        Stop(bindable);
        base.OnDetachingFrom(bindable);
    }

    private static void OnValueChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var behavior = (PopOnIncreaseBehavior)bindable;
        if (behavior.AssociatedObject is not { } element) return;
        Stop(element);
        if (!CanAnimate(element)
            || !MotionPolicy.ShouldCelebrateIncrease(behavior.AnimateChanges, Motion.IsReduced, (int)oldValue, (int)newValue))
            return;
        var pop = new Animation
        {
            { 0, PeakAt, new Animation(v => element.Scale = v, 1, PeakScale, Easing.SpringOut) },
            { PeakAt, 1, new Animation(v => element.Scale = v, PeakScale, 1, Easing.CubicOut) }
        };
        pop.Commit(element, AnimationName, length: MotionPolicy.CelebrationMs, finished: (_, _) => element.Scale = 1);
    }

    private static void OnUnloaded(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) Stop(element);
    }

    private static void Stop(VisualElement element)
    {
        element.AbortAnimation(AnimationName);
        element.Scale = 1;
    }
}
