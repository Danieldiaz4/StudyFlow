namespace StudyFlow.Services;

/// <summary>Tono de los avisos de la sesión. Los números se guardan: no se reutilizan.</summary>
public enum AlertSound
{
    None = 0,
    Bell = 1,
    Bowl = 2,
    Marimba = 3,
    Harp = 4
}

/// <summary>Tono y volumen de los avisos, elegidos en Tú → Ajustes y guardados en <see cref="IPreferences"/>.</summary>
public sealed class SoundSettingsService(IPreferences preferences)
{
    public const string SoundKey = "alert_sound";
    public const string VolumeKey = "alert_volume";
    public const int DefaultVolume = 70;

    /// <summary>Tono elegido; sin elección o con un valor desconocido, la campana.</summary>
    public AlertSound Sound
    {
        get
        {
            var sound = (AlertSound)preferences.Get(SoundKey, (int)AlertSound.Bell);
            return Enum.IsDefined(sound) ? sound : AlertSound.Bell;
        }
        set => preferences.Set(SoundKey, (int)value);
    }

    /// <summary>Volumen de 0 a 100, aparte del volumen del sistema.</summary>
    public int Volume
    {
        get => Math.Clamp(preferences.Get(VolumeKey, DefaultVolume), 0, 100);
        set => preferences.Set(VolumeKey, Math.Clamp(value, 0, 100));
    }

    /// <summary>Archivo del tono en <c>Resources/Raw</c> (los genera <c>tools/sounds/generate.mjs</c>).</summary>
    public static string? FileName(AlertSound sound) => sound switch
    {
        AlertSound.Bell => "alert_bell.wav",
        AlertSound.Bowl => "alert_bowl.wav",
        AlertSound.Marimba => "alert_marimba.wav",
        AlertSound.Harp => "alert_harp.wav",
        _ => null
    };
}
