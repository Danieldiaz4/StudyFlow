using StudyFlow.Services;

namespace StudyFlow.Helpers;

/// <summary>Lo que suena de fondo: lluvia, naturaleza o el archivo de <paramref name="FilePath"/>.</summary>
public sealed record BackgroundSoundSource(BackgroundSound Sound, string? FilePath);

/// <summary>
/// Sonido de fondo continuo con el audio nativo. Solo Windows (<c>Platforms/Windows/Helpers/BackgroundSoundPlatformService</c>);
/// en el resto no se ofrece. Se puede llamar desde cualquier hilo y ningún método espera a que cambie el sonido.
/// </summary>
public interface IBackgroundSoundPlatformService
{
    bool IsSupported { get; }

    /// <summary>El sonido en marcha se ha cortado por un error (por ejemplo, un formato que no se puede leer).</summary>
    event EventHandler? Failed;

    /// <summary>
    /// Empieza a sonar sin fin, subiendo poco a poco, y sustituye a lo anterior. Lanza <see cref="FileNotFoundException"/> si el
    /// archivo no está y otra excepción si no se puede abrir.
    /// </summary>
    /// <param name="volume">De 0 a 1.</param>
    Task PlayAsync(BackgroundSoundSource source, double volume);

    /// <summary>Lleva el volumen (de 0 a 1) al nuevo valor durante <paramref name="fade"/>.</summary>
    void SetVolume(double volume, TimeSpan fade);

    /// <summary>Deja de sonar, con una bajada corta para que no se oiga un chasquido.</summary>
    void Stop();
}

/// <summary>Sin sonido de fondo: Android, iOS, Mac Catalyst y <c>net10.0</c> (tests).</summary>
public sealed class NoBackgroundSoundPlatformService : IBackgroundSoundPlatformService
{
    public bool IsSupported => false;
    public event EventHandler? Failed { add { } remove { } }
    public Task PlayAsync(BackgroundSoundSource source, double volume) => Task.CompletedTask;
    public void SetVolume(double volume, TimeSpan fade) { }
    public void Stop() { }
}
