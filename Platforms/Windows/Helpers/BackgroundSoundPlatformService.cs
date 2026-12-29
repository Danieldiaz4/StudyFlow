using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Services;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Sonido de fondo con <see cref="MediaPlayer"/>. La lluvia y la naturaleza se generan en tramos cortos según se van oyendo; el archivo propio se
/// repite y baja y sube un instante en la unión para que no se oiga un chasquido. Hay como mucho uno sonando (más otro que se
/// apaga). Suena aparte de los avisos y de la música de otras apps.
/// </summary>
public sealed class BackgroundSoundPlatformService(ILogger<BackgroundSoundPlatformService> logger) : IBackgroundSoundPlatformService
{
    private readonly Lock _sync = new();
    private Playback? _current;
    private int _version;
    private double _volume;

    public bool IsSupported => true;

    public event EventHandler? Failed;

    public Task PlayAsync(BackgroundSoundSource source, double volume)
    {
        int version;
        lock (_sync)
        {
            Stop();
            version = ++_version;
            _volume = volume;
        }
        // Fuera del hilo de la UI: el primer reproductor carga los componentes de audio y el archivo puede estar en red.
        return Task.Run(async () =>
        {
            // Windows da otro error si falta la unidad entera (un USB quitado): para la persona es lo mismo.
            if (source.Sound == BackgroundSound.File && !File.Exists(source.FilePath))
                throw new FileNotFoundException("No está el archivo elegido como sonido de fondo.");
            var media = source.Sound == BackgroundSound.File
                ? MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(source.FilePath))
                : MediaSource.CreateFromMediaStreamSource(new AmbientStream(source.Sound).Source);
            var playback = new Playback(media, isLoop: source.Sound == BackgroundSound.File);
            playback.Player.MediaFailed += (_, args) => OnFailed(playback, args);
            lock (_sync)
            {
                // Mientras se abría se paró o se pidió otro.
                if (version != _version)
                {
                    _ = Task.Run(playback.Dispose);
                    return;
                }
                _current = playback;
                playback.Start(_volume);
            }
        });
    }

    public void SetVolume(double volume, TimeSpan fade)
    {
        lock (_sync)
        {
            _volume = volume;
            _current?.FadeTo(volume, fade);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _version++;
            _current?.FadeOutAndDispose();
            _current = null;
        }
    }

    private void OnFailed(Playback playback, MediaPlayerFailedEventArgs args)
    {
        logger.LogWarning(args.ExtendedErrorCode, "Se cortó el sonido de fondo: {Error} {Message}", args.Error, args.ErrorMessage);
        // En otro hilo: el reproductor no se puede liberar desde sus propios eventos.
        _ = Task.Run(() =>
        {
            bool wasCurrent;
            lock (_sync)
            {
                wasCurrent = ReferenceEquals(_current, playback);
                if (wasCurrent) _current = null;
            }
            playback.Dispose();
            if (wasCurrent) Failed?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>Sonido generado sin fin para <see cref="MediaPlayer"/>: cada tramo se genera cuando lo pide.</summary>
    private sealed class AmbientStream
    {
        private const int FramesPerSample = AmbientSoundGenerator.SampleRate / 5;
        private readonly AmbientSoundGenerator _generator;
        private readonly short[] _samples = new short[FramesPerSample * AmbientSoundGenerator.Channels];
        private long _frames;

        public AmbientStream(BackgroundSound sound)
        {
            _generator = new AmbientSoundGenerator(sound);
            var format = AudioEncodingProperties.CreatePcm(AmbientSoundGenerator.SampleRate, AmbientSoundGenerator.Channels, 16);
            Source = new MediaStreamSource(new AudioStreamDescriptor(format)) { CanSeek = false, BufferTime = TimeSpan.FromMilliseconds(500) };
            // Sin -=: la fuente y este objeto se sueltan juntos con el reproductor.
            Source.SampleRequested += OnSampleRequested;
        }

        public MediaStreamSource Source { get; }

        // Una petición cada vez: la fuente no pide el tramo siguiente hasta tener este.
        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            _generator.Fill(_samples);
            var bytes = new byte[_samples.Length * sizeof(short)];
            Buffer.BlockCopy(_samples, 0, bytes, 0, bytes.Length);
            var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromSeconds(_frames / (double)AmbientSoundGenerator.SampleRate));
            sample.Duration = TimeSpan.FromSeconds(FramesPerSample / (double)AmbientSoundGenerator.SampleRate);
            sample.KeyFrame = true;
            _frames += FramesPerSample;
            args.Request.Sample = sample;
        }
    }

    /// <summary>
    /// Un reproductor y su volumen, que cambia poco a poco con un temporizador que solo corre mientras hace falta: durante un
    /// cambio y, con un archivo, cerca de la unión.
    /// </summary>
    private sealed class Playback : IDisposable
    {
        private const int StepMs = 25;
        private const int FadeInMs = 1500;
        private const int FadeOutMs = 250;
        private static readonly TimeSpan LoopEdge = TimeSpan.FromMilliseconds(300);

        private readonly Lock _gate = new();
        private readonly MediaSource _source;
        private readonly bool _isLoop;
        private readonly Timer _timer;
        private double _from, _gain, _target;
        private long _fadeStart, _fadeMs;
        private bool _isClosing, _isDisposed;

        public Playback(MediaSource source, bool isLoop)
        {
            _source = source;
            _isLoop = isLoop;
            _timer = new Timer(static state => ((Playback)state!).Step(), this, Timeout.Infinite, Timeout.Infinite);
            Player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Other, Volume = 0, IsLoopingEnabled = isLoop };
            // Sin controles multimedia del sistema: las teclas de música siguen siendo de la app de música.
            Player.CommandManager.IsEnabled = false;
            Player.Source = source;
        }

        public MediaPlayer Player { get; }

        public void Start(double volume)
        {
            Player.Play();
            FadeTo(volume, TimeSpan.FromMilliseconds(FadeInMs));
        }

        public void FadeTo(double volume, TimeSpan fade)
        {
            lock (_gate)
            {
                if (_isDisposed || _isClosing) return;
                BeginFade(volume, (long)fade.TotalMilliseconds);
            }
        }

        public void FadeOutAndDispose()
        {
            lock (_gate)
            {
                if (_isDisposed || _isClosing) return;
                _isClosing = true;
                BeginFade(0, FadeOutMs);
            }
        }

        private void BeginFade(double volume, long milliseconds)
        {
            _from = _gain;
            _target = volume;
            _fadeStart = Environment.TickCount64;
            _fadeMs = milliseconds;
            _timer.Change(0, Timeout.Infinite);
        }

        private void Step()
        {
            lock (_gate)
            {
                if (_isDisposed) return;
                var progress = _fadeMs <= 0 ? 1 : Math.Min(1, (Environment.TickCount64 - _fadeStart) / (double)_fadeMs);
                _gain = _from + (_target - _from) * progress;
                var (edge, untilEdge) = GetLoopEdge();
                Player.Volume = Math.Clamp(_gain * edge, 0, 1);
                if (progress < 1 || edge < 1) _timer.Change(StepMs, Timeout.Infinite);
                else if (_isLoop && !_isClosing) _timer.Change((int)Math.Clamp(untilEdge.TotalMilliseconds, StepMs, 1000), Timeout.Infinite);
                if (progress < 1 || !_isClosing) return;
            }
            Dispose();
        }

        // Cerca del principio y del final del archivo, de 1 a 0; y cuánto falta para el final.
        private (double Gain, TimeSpan Until) GetLoopEdge()
        {
            if (!_isLoop) return (1, TimeSpan.MaxValue);
            var length = Player.PlaybackSession.NaturalDuration;
            if (length <= TimeSpan.Zero) return (1, TimeSpan.Zero);
            var edge = LoopEdge < length / 4 ? LoopEdge : length / 4;
            var position = Player.PlaybackSession.Position;
            var left = length - position;
            return (Math.Clamp(Math.Min(position / edge, left / edge), 0, 1), left - edge);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_isDisposed) return;
                _isDisposed = true;
                _timer.Dispose();
            }
            Player.Source = null;
            Player.Dispose();
            _source.Dispose();
        }
    }
}
