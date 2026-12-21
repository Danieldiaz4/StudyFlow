using System.Globalization;

namespace StudyFlow.Helpers;

/// <summary>
/// Cifra que sube contando (design-system §13): el behavior es el dueño del <c>Text</c> del Label (el Label no debe
/// enlazar <c>Text</c>, se pisarían). Pone <see cref="Format"/> con <see cref="Value"/> y, si el valor sube con
/// <see cref="AnimateChanges"/> y sin «reducir movimiento», cuenta del valor anterior al nuevo en
/// <see cref="MotionPolicy.CelebrationMs"/>. Al descargarse o recibir otro valor, la cuenta se corta en el valor final.
/// </summary>
public sealed class CountUpBehavior : BindingContextBehavior<Label>
{
    private const string AnimationName = nameof(CountUpBehavior);

    // Cifra que se ve ahora (también a mitad de la cuenta); null antes de engancharse.
    private int? _shown;

    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(int), typeof(CountUpBehavior), 0, propertyChanged: OnValueChanged);
    public static readonly BindableProperty FormatProperty = BindableProperty.Create(
        nameof(Format), typeof(string), typeof(CountUpBehavior), "{0}", propertyChanged: OnFormatChanged);
    public static readonly BindableProperty AnimateChangesProperty = BindableProperty.Create(
        nameof(AnimateChanges), typeof(bool), typeof(CountUpBehavior), false);

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>Formato compuesto con un solo hueco, p. ej. «{0} %».</summary>
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    public bool AnimateChanges { get => (bool)GetValue(AnimateChangesProperty); set => SetValue(AnimateChangesProperty, value); }

    protected override void OnAttachedTo(Label bindable)
    {
        base.OnAttachedTo(bindable);
        bindable.Unloaded += OnUnloaded;
        ShowValue(bindable, Value);
    }

    protected override void OnDetachingFrom(Label bindable)
    {
        bindable.Unloaded -= OnUnloaded;
        bindable.AbortAnimation(AnimationName);
        base.OnDetachingFrom(bindable);
    }

    private static void OnValueChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var behavior = (CountUpBehavior)bindable;
        if (behavior.AssociatedObject is not { } label) return;
        // Un valor nuevo a mitad de la cuenta sigue desde la cifra que se ve, no desde el valor anterior.
        var from = behavior._shown ?? (int)oldValue;
        var to = (int)newValue;
        label.AbortAnimation(AnimationName);
        if (!CanAnimate(label) || !MotionPolicy.ShouldCelebrateIncrease(behavior.AnimateChanges, Motion.IsReduced, from, to))
        {
            behavior.ShowValue(label, to);
            return;
        }
        behavior.ShowValue(label, from);
        label.Animate(AnimationName, v => behavior.ShowValue(label, (int)Math.Round(v)), from, to,
            length: MotionPolicy.CelebrationMs, easing: Easing.CubicOut,
            finished: (_, _) => behavior.ShowValue(label, behavior.Value));
    }

    private static void OnFormatChanged(BindableObject bindable, object oldValue, object newValue)
    {
        var behavior = (CountUpBehavior)bindable;
        if (behavior.AssociatedObject is { } label) behavior.ShowValue(label, behavior.Value);
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (sender is not Label label) return;
        label.AbortAnimation(AnimationName);
        ShowValue(label, Value);
    }

    private void ShowValue(Label label, int value)
    {
        _shown = value;
        label.Text = string.Format(CultureInfo.CurrentCulture, Format ?? "{0}", value);
    }
}
