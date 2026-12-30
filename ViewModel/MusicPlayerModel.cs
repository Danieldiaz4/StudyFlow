using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;

namespace StudyFlow.ViewModel;

/// <summary>
/// Música de otra app (Spotify, un vídeo en el navegador…) en la pantalla de sesión, parte de <see cref="SessionViewModel"/>: qué suena, pausar o
/// reanudar y pasar a la siguiente. No depende de la sesión: pausarla no toca la música. Un fallo solo se registra.
/// </summary>
public sealed class MusicPlayerModel : ObservableObject
{
    private readonly IMusicPlayerPlatformService? _player;
    private readonly ILogger _logger;
    private MusicPlayerState? _state;
    private IMusicPlayerWatch? _watch;
    // Cambia al entrar y al salir: un aviso de un seguimiento anterior ya no cuenta.
    private int _version;

    /// <param name="player">Sin él (o en una plataforma sin este control) no se muestra nada.</param>
    public MusicPlayerModel(IMusicPlayerPlatformService? player, ILogger logger)
    {
        _player = player;
        _logger = logger;
        ToggleCommand = new AsyncRelayCommand(ToggleAsync, OnErrorAsync, () => _state is { CanToggle: true });
        NextCommand = new AsyncRelayCommand(SkipNextAsync, OnErrorAsync, () => _state is { CanSkipNext: true });
    }

    /// <summary>Hay un reproductor abierto.</summary>
    public bool IsVisible => _state is not null;
    /// <summary>«Spotify · Título — Artista»; sin título, solo la app.</summary>
    public string NowPlaying => _state switch
    {
        null => string.Empty,
        { Title.Length: 0 } => AppName,
        { Artist.Length: 0 } => string.Format(CultureInfo.CurrentCulture, AppResources.MusicPlayer_NowPlayingNoArtist, AppName, _state.Title),
        _ => string.Format(CultureInfo.CurrentCulture, AppResources.MusicPlayer_NowPlaying, AppName, _state.Title, _state.Artist)
    };
    /// <summary>«Pausar música» o «Reanudar música».</summary>
    public string ToggleText => _state is { IsPlaying: true } ? AppResources.MusicPlayer_Pause : AppResources.MusicPlayer_Resume;
    public string ToggleDescription => string.Format(CultureInfo.CurrentCulture,
        _state is { IsPlaying: true } ? AppResources.MusicPlayer_PauseDescription : AppResources.MusicPlayer_ResumeDescription, AppName);
    public string NextDescription => string.Format(CultureInfo.CurrentCulture, AppResources.MusicPlayer_NextDescription, AppName);
    public AsyncRelayCommand ToggleCommand { get; }
    public AsyncRelayCommand NextCommand { get; }

    // «Spotify», «Chrome» (chrome.exe) o un nombre genérico: el identificador de una app de la Store no se entiende.
    private string AppName => _state?.AppId switch
    {
        null => string.Empty,
        var id when MusicPlayerState.IsSpotify(id) => "Spotify",
        // Los navegadores no siempre se identifican con su .exe; Firefox usa un código fijo.
        var id when id.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) => "Chrome",
        var id when id.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) => "Edge",
        var id when id.StartsWith("Firefox", StringComparison.OrdinalIgnoreCase) || id.StartsWith("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase) => "Firefox",
        var id when id.Length > 4 && id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) => char.ToUpper(id[0], CultureInfo.CurrentCulture) + id[1..^4],
        _ => AppResources.MusicPlayer_OtherApp
    };

    /// <summary>La pantalla de sesión se ve: empieza a seguir el reproductor.</summary>
    public void Enter()
    {
        if (_player?.IsSupported != true) return;
        Leave();
        var version = _version;
        var ui = SynchronizationContext.Current;
        _watch = _player.Watch(state =>
        {
            // Llega desde otros hilos.
            if (ui is null || SynchronizationContext.Current == ui) Apply(version, state);
            else ui.Post(_ => Apply(version, state), null);
        });
    }

    /// <summary>Deja de seguirlo. Conserva lo último visto para que la fila no salte al volver: el primer aviso lo corrige.</summary>
    public void Leave()
    {
        _version++;
        _watch?.Dispose();
        _watch = null;
    }

    private void Apply(int version, MusicPlayerState? state)
    {
        if (version != _version || state == _state) return;
        var wasVisible = IsVisible;
        _state = state;
        OnPropertyChanged(nameof(NowPlaying));
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(ToggleDescription));
        OnPropertyChanged(nameof(NextDescription));
        ToggleCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        if (wasVisible != IsVisible) OnPropertyChanged(nameof(IsVisible));
    }

    // Se pide lo que dice el botón, no «alternar»: si acaba de cambiar por otro lado, no hace lo contrario.
    private async Task ToggleAsync()
    {
        if (_watch is { } watch && _state is { } state) LogIfRefused(await watch.SetPlayingAsync(!state.IsPlaying));
    }

    private async Task SkipNextAsync()
    {
        if (_watch is { } watch) LogIfRefused(await watch.SkipNextAsync());
    }

    private void LogIfRefused(bool accepted)
    {
        if (!accepted) _logger.LogInformation("El reproductor de música no aceptó la orden.");
    }

    private Task OnErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "Falló una orden al reproductor de música.");
        return Task.CompletedTask;
    }
}
