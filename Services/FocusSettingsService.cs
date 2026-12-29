namespace StudyFlow.Services;

/// <summary>Vistas del modo enfoque. Los números se guardan: no se reutilizan.</summary>
public enum FocusScene
{
    Clock = 0,
    /// <summary>Pantalla completa en negro, sin reloj.</summary>
    Black = 1,
    Campfire = 2
}

/// <summary>Última vista elegida en el modo enfoque, guardada en <see cref="IPreferences"/>.</summary>
public sealed class FocusSettingsService(IPreferences preferences)
{
    public const string SceneKey = "focus_scene";

    /// <summary>Sin elección o con un valor desconocido, el reloj.</summary>
    public FocusScene Scene
    {
        get
        {
            var scene = (FocusScene)preferences.Get(SceneKey, (int)FocusScene.Clock);
            return Enum.IsDefined(scene) ? scene : FocusScene.Clock;
        }
        set => preferences.Set(SceneKey, (int)value);
    }
}
