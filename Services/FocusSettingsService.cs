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

    public const string AnimateCampfireKey = "focus_campfire_animated";

    /// <summary>Hoguera en movimiento aunque el sistema reduzca las animaciones. Solo si la persona lo pide.</summary>
    public bool AnimateCampfire
    {
        get => preferences.Get(AnimateCampfireKey, false);
        set => preferences.Set(AnimateCampfireKey, value);
    }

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
