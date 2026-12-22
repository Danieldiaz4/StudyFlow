namespace StudyFlow.Services;

/// <summary>
/// Aspecto elegido en Tú → Ajustes, guardado en <see cref="IPreferences"/>. <see cref="AppTheme.Unspecified"/> sigue el
/// tema del sistema. No toca la UI: <c>App</c> lo aplica con <c>UserAppTheme</c> al arrancar y con cada <see cref="Changed"/>.
/// </summary>
public sealed class ThemeService(IPreferences preferences)
{
    public const string ThemeKey = "app_theme";

    public event EventHandler? Changed;

    /// <summary>Tema guardado; sin elección o con un valor desconocido, el del sistema.</summary>
    public AppTheme Theme => (AppTheme)preferences.Get(ThemeKey, (int)AppTheme.Unspecified) switch
    {
        AppTheme.Light => AppTheme.Light,
        AppTheme.Dark => AppTheme.Dark,
        _ => AppTheme.Unspecified
    };

    public void Save(AppTheme theme)
    {
        if (theme == Theme) return;
        preferences.Set(ThemeKey, (int)theme);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
