namespace StudyFlow.Helpers;

/// <summary>
/// Lo que suena en otra app del equipo. El título y el artista son privados: solo se enseñan en pantalla, nunca se guardan,
/// se envían ni se escriben en el registro.
/// </summary>
/// <param name="AppId">Identificador de Windows de la app («Spotify.exe», «chrome.exe»…).</param>
/// <param name="CanToggle">Deja pausar (si suena) o reanudar (si no).</param>
public sealed record MusicPlayerState(string AppId, string Title, string Artist, bool IsPlaying, bool CanToggle, bool CanSkipNext)
{
    /// <summary>Spotify de escritorio («Spotify.exe») o de Microsoft Store («SpotifyAB.SpotifyMusic_…»).</summary>
    public static bool IsSpotify(string appId) =>
        appId.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase) || appId.StartsWith("SpotifyAB.SpotifyMusic", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Cuál se sigue de los que hay abiertos: manda el que suena. Si suenan varios, el que ya se seguía y, si no, Spotify o el actual de
    /// Windows. Con todos en pausa se queda el que se seguía, para poder reanudarlo. Null si no hay ninguno.
    /// </summary>
    public static string? Choose(IReadOnlyList<(string AppId, bool IsPlaying)> players, string? followed, string? current)
    {
        var playing = players.Where(player => player.IsPlaying).ToList();
        var options = playing.Count > 0 ? playing : players;
        return options.Select(player => player.AppId)
            .OrderByDescending(id => id == followed).ThenByDescending(IsSpotify).ThenByDescending(id => id == current)
            .FirstOrDefault();
    }
}

/// <summary>
/// Reproductor de música que ya está abierto en el equipo (Spotify, un vídeo en el navegador…: el que esté sonando, según <see cref="MusicPlayerState.Choose"/>), sin cuentas
/// ni conexión. Solo Windows (<c>Platforms/Windows/Helpers/MusicPlayerPlatformService</c>); en el resto no se ofrece.
/// </summary>
public interface IMusicPlayerPlatformService
{
    bool IsSupported { get; }

    /// <summary>
    /// Empieza a seguir el reproductor hasta que se libere el resultado. Avisa siempre al menos una vez, con null si no hay
    /// ninguno, y desde cualquier hilo; puede llegar un último aviso justo después de liberarlo.
    /// </summary>
    IMusicPlayerWatch Watch(Action<MusicPlayerState?> onChanged);
}

/// <summary>Seguimiento en marcha. Las órdenes van al reproductor del último aviso y devuelven falso si no las acepta.</summary>
public interface IMusicPlayerWatch : IDisposable
{
    Task<bool> SetPlayingAsync(bool isPlaying);
    Task<bool> SkipNextAsync();
}

/// <summary>Sin control de la música: Android, iOS, Mac Catalyst y <c>net10.0</c> (tests).</summary>
public sealed class NoMusicPlayerPlatformService : IMusicPlayerPlatformService
{
    public bool IsSupported => false;
    public IMusicPlayerWatch Watch(Action<MusicPlayerState?> onChanged) => new NoWatch();

    private sealed class NoWatch : IMusicPlayerWatch
    {
        public Task<bool> SetPlayingAsync(bool isPlaying) => Task.FromResult(false);
        public Task<bool> SkipNextAsync() => Task.FromResult(false);
        public void Dispose() { }
    }
}
