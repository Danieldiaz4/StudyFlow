namespace StudyFlow.Views;

/// <summary>Música de otra app durante la sesión. Usa un <c>MusicPlayerModel</c>. Lógica de vista: los colores sobre lo oscuro.</summary>
public partial class SessionMusicPlayerView : ContentView
{
    public static readonly BindableProperty IsOnDarkProperty = BindableProperty.Create(
        nameof(IsOnDark), typeof(bool), typeof(SessionMusicPlayerView), false,
        propertyChanged: static (view, _, _) => ((SessionMusicPlayerView)view).ApplyDarkColors());

    public SessionMusicPlayerView() => InitializeComponent();

    /// <summary>Sobre una escena oscura: usa los colores oscuros también con el tema claro. Se fija al crear la vista.</summary>
    public bool IsOnDark { get => (bool)GetValue(IsOnDarkProperty); set => SetValue(IsOnDarkProperty, value); }

    private void ApplyDarkColors()
    {
        if (!IsOnDark) return;
        NowPlayingLabel.TextColor = Color("MutedDark");
        ToggleButton.TextColor = NextButton.TextColor = Color("BrandDark");
    }

    private static Color Color(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color ? color : Colors.Gray;
}
