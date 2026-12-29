using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Tonos de aviso con <see cref="MediaPlayer"/>. Suenan también con la ventana minimizada. Hay como mucho un reproductor: se
/// libera al terminar, al fallar o al empezar otro tono.
/// </summary>
public sealed class AlertSoundPlatformService(ILogger<AlertSoundPlatformService> logger) : IAlertSoundPlatformService
{
    private Playback? _current;

    public bool PlaysInBackground => true;

    // Fuera del hilo de la UI: crear el primer reproductor carga los componentes de audio del sistema.
    public Task PlayAsync(string fileName, double volume) => Task.Run(async () =>
    {
        var stream = await FileSystem.Current.OpenAppPackageFileAsync(fileName).ConfigureAwait(false);
        var playback = new Playback(stream, volume);
        playback.Player.MediaEnded += (_, _) => Release(playback);
        playback.Player.MediaFailed += (_, args) =>
        {
            logger.LogWarning(args.ExtendedErrorCode, "No se pudo reproducir el tono: {Error} {Message}", args.Error, args.ErrorMessage);
            Release(playback);
        };
        Interlocked.Exchange(ref _current, playback)?.Dispose();
        playback.Player.Play();
    });

    // En otro hilo: el reproductor no se puede liberar desde sus propios eventos.
    private void Release(Playback playback)
    {
        Interlocked.CompareExchange(ref _current, null, playback);
        _ = Task.Run(playback.Dispose);
    }

    private sealed class Playback : IDisposable
    {
        private readonly Stream _stream;
        private readonly MediaSource _source;
        private int _disposed;

        public Playback(Stream stream, double volume)
        {
            _stream = stream;
            _source = MediaSource.CreateFromStream(stream.AsRandomAccessStream(), "audio/wav");
            Player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Alerts, Volume = volume };
            // Sin controles multimedia del sistema: un aviso no es una canción.
            Player.CommandManager.IsEnabled = false;
            Player.Source = _source;
        }

        public MediaPlayer Player { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Player.Source = null;
            Player.Dispose();
            _source.Dispose();
            _stream.Dispose();
        }
    }
}
