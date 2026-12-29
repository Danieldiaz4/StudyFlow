namespace StudyFlow.Helpers;

/// <summary>
/// Reproduce los tonos de aviso con el audio nativo: <c>Platforms/&lt;OS&gt;/Helpers/AlertSoundPlatformService</c>.
/// </summary>
public interface IAlertSoundPlatformService
{
    /// <summary>
    /// El tono también suena con la app en segundo plano (Windows, minimizada). En Android e iOS avisa entonces la
    /// notificación del sistema.
    /// </summary>
    bool PlaysInBackground { get; }

    /// <summary>
    /// Empieza a reproducir un archivo de <c>Resources/Raw</c> y vuelve sin esperar al final; corta el tono anterior.
    /// Se puede llamar desde cualquier hilo. Puede lanzar si el audio falla.
    /// </summary>
    /// <param name="volume">De 0 a 1.</param>
    Task PlayAsync(string fileName, double volume);
}

/// <summary>Sin audio: Mac Catalyst y <c>net10.0</c> (tests).</summary>
public sealed class NoAlertSoundPlatformService : IAlertSoundPlatformService
{
    public bool PlaysInBackground => false;
    public Task PlayAsync(string fileName, double volume) => Task.CompletedTask;
}
