namespace StudyFlow.Helpers;

/// <summary>
/// Pulso al tocar una tarjeta (design-system §13): escala 1 → 0,97 → 1 en <see cref="MotionPolicy.PressMs"/>, con
/// <c>CubicOut</c>. Es un pulso y no un estado «mantener pulsado»: en Android el desplazamiento de una lista puede no
/// mandar el Released y la tarjeta se quedaría encogida.
/// <list type="bullet">
/// <item>En una tarjeta (Setter del estilo <c>TappableCard</c>): pulsa con el <c>Tapped</c> de sus
/// <see cref="TapGestureRecognizer"/>, enganchados mientras está cargada.</item>
/// <item>En un botón (Setter de <c>RowOverlayButton</c>): con su <c>Clicked</c> (no <c>Pressed</c>: desplazar una lista
/// en Android no debe dar el pulso) pulsa el ancestro más cercano que tenga
/// <c>PressFeedback.IsEnabled</c> (la tarjeta que tapa); si no hay ninguno, no hace nada.</item>
/// </list>
/// Con «reducir movimiento» no hay pulso. Al descargarse se corta con la escala en 1.
/// </summary>
public static class PressFeedback
{
    private const string AnimationName = nameof(PressFeedback);
    private const double PressedScale = 0.97;

    public static readonly BindableProperty IsEnabledProperty = BindableProperty.CreateAttached(
        "IsEnabled", typeof(bool), typeof(PressFeedback), false, propertyChanged: OnIsEnabledChanged);

    // Reconocedores enganchados a la tarjeta mientras está cargada, para soltarlos al descargarse.
    private static readonly BindableProperty HookedTapsProperty = BindableProperty.CreateAttached(
        "HookedTaps", typeof(List<TapGestureRecognizer>), typeof(PressFeedback), null);

    public static bool GetIsEnabled(BindableObject view) => (bool)view.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(BindableObject view, bool value) => view.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(BindableObject bindable, object oldValue, object newValue)
    {
        if (bindable is Button button)
        {
            button.Clicked -= OnButtonClicked;
            if ((bool)newValue) button.Clicked += OnButtonClicked;
            return;
        }
        if (bindable is not View view) return;
        view.Loaded -= OnCardLoaded;
        view.Unloaded -= OnCardUnloaded;
        UnhookTaps(view);
        Stop(view);
        if (!(bool)newValue) return;
        view.Loaded += OnCardLoaded;
        view.Unloaded += OnCardUnloaded;
        // Un DataTrigger puede activar el estilo con la tarjeta ya en pantalla.
        if (view.IsLoaded) HookTaps(view);
    }

    private static void OnCardLoaded(object? sender, EventArgs e)
    {
        if (sender is View view) HookTaps(view);
    }

    private static void OnCardUnloaded(object? sender, EventArgs e)
    {
        if (sender is not View view) return;
        UnhookTaps(view);
        Stop(view);
    }

    // Se engancha al cargar: los reconocedores del XAML pueden añadirse después de aplicar el estilo.
    private static void HookTaps(View view)
    {
        UnhookTaps(view);
        var taps = view.GestureRecognizers.OfType<TapGestureRecognizer>().ToList();
        if (taps.Count == 0) return;
        foreach (var tap in taps) tap.Tapped += OnCardTapped;
        view.SetValue(HookedTapsProperty, taps);
    }

    private static void UnhookTaps(View view)
    {
        if (view.GetValue(HookedTapsProperty) is not List<TapGestureRecognizer> taps) return;
        foreach (var tap in taps) tap.Tapped -= OnCardTapped;
        view.ClearValue(HookedTapsProperty);
    }

    private static void OnCardTapped(object? sender, TappedEventArgs e)
    {
        if (sender is TapGestureRecognizer { Parent: VisualElement card }) Pulse(card);
    }

    private static void OnButtonClicked(object? sender, EventArgs e)
    {
        for (var parent = (sender as Element)?.Parent; parent is not null and not Page; parent = parent.Parent)
        {
            if (parent is VisualElement card && GetIsEnabled(card))
            {
                Pulse(card);
                return;
            }
        }
    }

    private static void Pulse(VisualElement card)
    {
        Stop(card);
        if (!card.IsLoaded || !MotionPolicy.ShouldAnimate(Motion.IsReduced)) return;
        var pulse = new Animation
        {
            { 0, 0.5, new Animation(v => card.Scale = v, 1, PressedScale, Easing.CubicOut) },
            { 0.5, 1, new Animation(v => card.Scale = v, PressedScale, 1, Easing.CubicOut) }
        };
        pulse.Commit(card, AnimationName, length: MotionPolicy.PressMs, finished: (_, _) => card.Scale = 1);
    }

    private static void Stop(VisualElement card)
    {
        card.AbortAnimation(AnimationName);
        card.Scale = 1;
    }
}
