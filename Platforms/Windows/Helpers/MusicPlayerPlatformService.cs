using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using Windows.Foundation;
using Windows.Media.Control;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using PlayerSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Controles multimedia de Windows (los mismos de las teclas de música). Sin empaquetar, como StudyFlow, no piden permiso; en un
/// paquete MSIX haría falta la capacidad <c>globalMediaControl</c> del manifiesto.
/// </summary>
public sealed class MusicPlayerPlatformService(ILogger<MusicPlayerPlatformService> logger) : IMusicPlayerPlatformService
{
    public bool IsSupported => true;

    public IMusicPlayerWatch Watch(Action<MusicPlayerState?> onChanged) => new PlayerWatch(onChanged, logger);

    /// <summary>
    /// Los eventos de Windows llegan en cualquier hilo y a ráfagas: solo dejan un aviso en <see cref="_changes"/>. Un único bucle
    /// se suscribe, lee y avisa, así que una lectura antigua nunca pisa a una más nueva.
    /// </summary>
    private sealed class PlayerWatch : IMusicPlayerWatch
    {
        // Un reproductor que se está cerrando puede no contestar.
        private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3);

        private readonly Action<MusicPlayerState?> _onChanged;
        private readonly ILogger _logger;
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationToken _stopped;
        private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        private readonly TypedEventHandler<SessionManager, SessionsChangedEventArgs> _onSessions;
        private readonly TypedEventHandler<SessionManager, CurrentSessionChangedEventArgs> _onCurrent;
        private readonly TypedEventHandler<PlayerSession, PlaybackInfoChangedEventArgs> _onPlayback;
        private readonly TypedEventHandler<PlayerSession, MediaPropertiesChangedEventArgs> _onMedia;
        // Todos los abiertos: hay que enterarse de cuándo empieza a sonar otro.
        private readonly List<PlayerSession> _sessions = [];
        private volatile PlayerSession? _session;
        private string? _followed;
        private volatile bool _sessionsChanged = true;
        private bool _isDisposed;

        public PlayerWatch(Action<MusicPlayerState?> onChanged, ILogger logger)
        {
            _onChanged = onChanged;
            _logger = logger;
            _stopped = _stop.Token;
            _onSessions = (_, _) => OnSessionsChanged();
            _onCurrent = (_, _) => OnSessionsChanged();
            _onPlayback = (_, _) => _changes.Writer.TryWrite(true);
            _onMedia = (_, _) => _changes.Writer.TryWrite(true);
            _changes.Writer.TryWrite(true);
            _ = Task.Run(RunAsync);
        }

        public Task<bool> SetPlayingAsync(bool isPlaying) =>
            SendAsync(session => isPlaying ? session.TryPlayAsync() : session.TryPauseAsync());

        public Task<bool> SkipNextAsync() => SendAsync(session => session.TrySkipNextAsync());

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            // El bucle termina y suelta las suscripciones en su hilo.
            _stop.Cancel();
            _stop.Dispose();
        }

        private async Task<bool> SendAsync(Func<PlayerSession, IAsyncOperation<bool>> send) =>
            _session is { } session && await send(session).AsTask().WaitAsync(ReplyTimeout).ConfigureAwait(false);

        private void OnSessionsChanged()
        {
            _sessionsChanged = true;
            _changes.Writer.TryWrite(true);
        }

        private async Task RunAsync()
        {
            SessionManager? manager = null;
            try
            {
                manager = await SessionManager.RequestAsync().AsTask(_stopped).ConfigureAwait(false);
                manager.SessionsChanged += _onSessions;
                manager.CurrentSessionChanged += _onCurrent;
                while (await _changes.Reader.WaitToReadAsync(_stopped).ConfigureAwait(false))
                {
                    _changes.Reader.TryRead(out _);
                    var state = await ReadAsync(manager).ConfigureAwait(false);
                    if (!_stopped.IsCancellationRequested) _onChanged(state);
                }
            }
            catch (OperationCanceledException) when (_stopped.IsCancellationRequested)
            {
                // Se dejó de seguir.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se puede seguir el reproductor de música del equipo.");
                if (!_stopped.IsCancellationRequested) _onChanged(null);
            }
            finally
            {
                if (manager is not null)
                {
                    TryDetach(() => manager.SessionsChanged -= _onSessions);
                    TryDetach(() => manager.CurrentSessionChanged -= _onCurrent);
                }
                Attach([]);
            }
        }

        private async Task<MusicPlayerState?> ReadAsync(SessionManager manager)
        {
            try
            {
                if (_sessionsChanged)
                {
                    // Antes de leer: un cambio durante la lectura se vuelve a mirar.
                    _sessionsChanged = false;
                    Attach(manager.GetSessions());
                }
                Choose(manager.GetCurrentSession()?.SourceAppUserModelId);
                if (_session is not { } session || session.GetPlaybackInfo() is not { } playback || playback.PlaybackStatus == PlaybackStatus.Closed) return null;
                // Changing: el paso de una canción a otra. No está en pausa.
                var isPlaying = IsPlaying(playback.PlaybackStatus);
                var controls = playback.Controls;
                var (title, artist) = await ReadMediaAsync(session).ConfigureAwait(false);
                return new MusicPlayerState(session.SourceAppUserModelId, title, artist, isPlaying,
                    isPlaying ? controls.IsPauseEnabled : controls.IsPlayEnabled, controls.IsNextEnabled);
            }
            catch (Exception ex) when (!_stopped.IsCancellationRequested)
            {
                // Lo normal: se ha cerrado mientras se leía. Al siguiente aviso se busca de nuevo.
                _logger.LogDebug(ex, "No se pudo leer el reproductor de música.");
                _sessionsChanged = true;
                return null;
            }
        }

        // Sin título se siguen ofreciendo los botones.
        private async Task<(string Title, string Artist)> ReadMediaAsync(PlayerSession session)
        {
            try
            {
                var media = await session.TryGetMediaPropertiesAsync().AsTask(_stopped).WaitAsync(ReplyTimeout, _stopped).ConfigureAwait(false);
                return (media?.Title ?? string.Empty, media?.Artist ?? string.Empty);
            }
            catch (Exception ex) when (!_stopped.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "El reproductor de música no dice qué suena.");
                return (string.Empty, string.Empty);
            }
        }

        private static bool IsPlaying(PlaybackStatus status) => status is PlaybackStatus.Playing or PlaybackStatus.Changing;

        // Un navegador puede tener varios con el mismo identificador: entre ellos, el que suena.
        private void Choose(string? current)
        {
            var players = _sessions.Select(session => (Session: session, AppId: session.SourceAppUserModelId, IsPlaying: IsPlaying(session.GetPlaybackInfo()?.PlaybackStatus ?? PlaybackStatus.Closed))).ToList();
            var chosen = MusicPlayerState.Choose([.. players.Select(player => (player.AppId, player.IsPlaying))], _followed, current);
            if (chosen is not null) _followed = chosen;
            _session = players.Where(player => player.AppId == chosen).OrderByDescending(player => player.IsPlaying).FirstOrDefault().Session;
        }

        private void Attach(IReadOnlyList<PlayerSession> next)
        {
            _session = null;
            foreach (var previous in _sessions)
            {
                TryDetach(() => previous.PlaybackInfoChanged -= _onPlayback);
                TryDetach(() => previous.MediaPropertiesChanged -= _onMedia);
            }
            _sessions.Clear();
            foreach (var session in next)
            {
                _sessions.Add(session);
                session.PlaybackInfoChanged += _onPlayback;
                session.MediaPropertiesChanged += _onMedia;
            }
        }

        // El reproductor puede haberse cerrado: soltar una suscripción no debe impedir soltar las demás.
        private void TryDetach(Action detach)
        {
            try { detach(); }
            catch (Exception ex) { _logger.LogDebug(ex, "El reproductor de música ya no estaba al soltarlo."); }
        }
    }
}
