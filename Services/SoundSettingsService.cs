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

/// <summary>Sonido de fondo de la sesión. Los números se guardan: no se reutilizan.</summary>
public enum BackgroundSound
{
    None = 0,
    Rain = 1,
    /// <summary>Brisa entre las hojas, un arroyo lejano y pájaros.</summary>
    Nature = 2,
    /// <summary>Un archivo de audio de la persona (<see cref="SoundSettingsService.BackgroundFile"/>).</summary>
    File = 3
}

/// <summary>
/// Sonidos guardados en <see cref="IPreferences"/>: tono y volumen de los avisos (Tú → Ajustes) y fondo de la sesión con su
/// volumen (pantalla de sesión).
/// </summary>
public sealed class SoundSettingsService(IPreferences preferences)
{
    public const string SoundKey = "alert_sound";
    public const string VolumeKey = "alert_volume";
    public const int DefaultVolume = 70;
    public const string BackgroundSoundKey = "background_sound";
    public const string BackgroundVolumeKey = "background_volume";
    public const string BackgroundFileKey = "background_file";
    public const int DefaultBackgroundVolume = 40;
    /// <summary>Confirmación al pausar y al reanudar con la pantalla en negro.</summary>
    public const string PauseFile = "session_pause.wav";
    public const string ResumeFile = "session_resume.wav";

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

    /// <summary>Fondo elegido; sin elección, con un valor desconocido o sin la ruta del archivo, ninguno.</summary>
    public BackgroundSound BackgroundSound
    {
        get
        {
            var sound = (BackgroundSound)preferences.Get(BackgroundSoundKey, (int)BackgroundSound.None);
            return !Enum.IsDefined(sound) || (sound == BackgroundSound.File && BackgroundFile.Length == 0) ? BackgroundSound.None : sound;
        }
        set => preferences.Set(BackgroundSoundKey, (int)value);
    }

    /// <summary>Volumen del fondo, de 0 a 100.</summary>
    public int BackgroundVolume
    {
        get => Math.Clamp(preferences.Get(BackgroundVolumeKey, DefaultBackgroundVolume), 0, 100);
        set => preferences.Set(BackgroundVolumeKey, Math.Clamp(value, 0, 100));
    }

    /// <summary>Ruta del último archivo elegido como fondo; vacía si no hay. El archivo no se copia y puede haberse movido.</summary>
    public string BackgroundFile
    {
        get => preferences.Get(BackgroundFileKey, string.Empty);
        set => preferences.Set(BackgroundFileKey, value);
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
