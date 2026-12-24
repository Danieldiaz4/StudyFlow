namespace StudyFlow.Views;

public partial class BackTitleView : ContentView
{
    /// <summary>Pone esta vista como título de Shell de la página.</summary>
    public static readonly BindableProperty IsAttachedProperty = BindableProperty.CreateAttached(
        "IsAttached", typeof(bool), typeof(BackTitleView), false,
        propertyChanged: (bindable, _, newValue) => Shell.SetTitleView(bindable, (bool)newValue ? new BackTitleView() : null));

    // Un doble clic no retrocede dos páginas: cada página tiene su flecha en el mismo sitio, así que el tiempo es común.
    private const long DoubleClickMs = 500;
    private static long _lastClick = -DoubleClickMs;

    public static bool GetIsAttached(BindableObject page) => (bool)page.GetValue(IsAttachedProperty);

    public static void SetIsAttached(BindableObject page, bool value) => page.SetValue(IsAttachedProperty, value);

    public BackTitleView() => InitializeComponent();

    // Reenvío de la vista: hace lo mismo que el botón atrás del sistema, que la página puede interceptar (modo enfoque).
    private void OnBackClicked(object? sender, EventArgs e)
    {
        var now = Environment.TickCount64;
        if (now - _lastClick < DoubleClickMs) return;
        _lastClick = now;
        Shell.Current?.SendBackButtonPressed();
    }
}
