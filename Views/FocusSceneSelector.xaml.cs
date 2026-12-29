using System.Globalization;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Views;

/// <summary>Selector de la vista del enfoque. Lógica de vista: los colores de la opción elegida y de las demás.</summary>
public partial class FocusSceneSelector : ContentView
{
    public static readonly BindableProperty SelectedProperty = BindableProperty.Create(
        nameof(Selected), typeof(FocusScene), typeof(FocusSceneSelector), FocusScene.Clock, propertyChanged: Refresh);

    public static readonly BindableProperty IsOnDarkProperty = BindableProperty.Create(
        nameof(IsOnDark), typeof(bool), typeof(FocusSceneSelector), false, propertyChanged: Refresh);

    public FocusSceneSelector()
    {
        InitializeComponent();
        ApplyColors();
    }

    public FocusScene Selected { get => (FocusScene)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>Sobre una escena oscura: usa los colores oscuros también con el tema claro.</summary>
    public bool IsOnDark { get => (bool)GetValue(IsOnDarkProperty); set => SetValue(IsOnDarkProperty, value); }

    private static void Refresh(BindableObject bindable, object oldValue, object newValue) => ((FocusSceneSelector)bindable).ApplyColors();

    private void ApplyColors()
    {
        // Una propiedad puesta en el XAML puede llegar antes de crear los botones.
        if (CampfireButton is null) return;
        SetColor(Track, BackgroundColorProperty, "Surface2");
        SetColor(Track, Border.StrokeProperty, "Line");
        Apply(ClockButton, FocusScene.Clock);
        Apply(BlackButton, FocusScene.Black);
        Apply(CampfireButton, FocusScene.Campfire);
    }

    private void Apply(Button button, FocusScene scene)
    {
        var isSelected = scene == Selected;
        if (isSelected) SetColor(button, BackgroundColorProperty, "Brand");
        else button.BackgroundColor = Colors.Transparent;
        SetColor(button, Button.TextColorProperty, isSelected ? "OnBrand" : "Muted");
        SemanticProperties.SetDescription(button, isSelected
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Focus_SceneSelected, button.Text) : button.Text);
    }

    private void SetColor(BindableObject target, BindableProperty property, string key)
    {
        var dark = Color(key + "Dark");
        var light = IsOnDark ? dark : Color(key + "Light");
        if (property == Border.StrokeProperty)
            target.SetAppTheme<Brush>(property, new SolidColorBrush(light), new SolidColorBrush(dark));
        else target.SetAppThemeColor(property, light, dark);
    }

    private static Color Color(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color ? color : Colors.Gray;
}
