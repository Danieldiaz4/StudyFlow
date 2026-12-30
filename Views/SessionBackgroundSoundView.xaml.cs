namespace StudyFlow.Views;

/// <summary>Sonido de fondo de la sesión. Usa un <c>BackgroundSoundModel</c>. Lógica de vista: los colores sobre lo oscuro.</summary>
public partial class SessionBackgroundSoundView : ContentView
{
    public static readonly BindableProperty IsOnDarkProperty = BindableProperty.Create(
        nameof(IsOnDark), typeof(bool), typeof(SessionBackgroundSoundView), false,
        propertyChanged: static (view, _, _) => ((SessionBackgroundSoundView)view).ApplyDarkColors());

    public SessionBackgroundSoundView() => InitializeComponent();

    /// <summary>Sobre una escena oscura: usa los colores oscuros también con el tema claro. Se fija al crear la vista.</summary>
    public bool IsOnDark { get => (bool)GetValue(IsOnDarkProperty); set => SetValue(IsOnDarkProperty, value); }

    private void ApplyDarkColors()
    {
        if (!IsOnDark) return;
        ProblemLabel.TextColor = Color("PriorityHighTextDark");
        SummaryLabel.TextColor = VolumeTitle.TextColor = VolumeValue.TextColor = Color("MutedDark");
        ToggleButton.TextColor = ChangeButton.TextColor = Color("BrandDark");
        VolumeSlider.MinimumTrackColor = VolumeSlider.ThumbColor = Color("BrandDark");
        VolumeSlider.MaximumTrackColor = Color("TrackDark");
    }

    private static Color Color(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color ? color : Colors.Gray;
}
