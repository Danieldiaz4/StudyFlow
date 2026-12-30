using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class MusicPlayerModelTests
{
    private static readonly MusicPlayerState Playing = new("Spotify.exe", "Clair de lune", "Debussy", IsPlaying: true, CanToggle: true, CanSkipNext: true);
    private readonly FakeMusicPlayerPlatform _player = new();
    private readonly MusicPlayerModel _model;

    public MusicPlayerModelTests() => _model = new MusicPlayerModel(_player, NullLogger.Instance);

    [Fact]
    public async Task Commands_AskForWhatTheButtonSaysAndRespectThePlayer()
    {
        _model.Enter();
        Assert.False(_model.IsVisible);
        var watch = _player.Watches.Single();

        watch.Publish(Playing);
        Assert.True(_model.IsVisible);
        await _model.ToggleCommand.ExecuteAsync();
        watch.Publish(Playing with { IsPlaying = false });
        await _model.ToggleCommand.ExecuteAsync();
        await _model.NextCommand.ExecuteAsync();
        Assert.Equal(["pause", "play", "next"], watch.Orders);

        // Un anuncio: no deja pausar ni saltar.
        watch.Publish(Playing with { CanToggle = false, CanSkipNext = false });
        await _model.ToggleCommand.ExecuteAsync();
        await _model.NextCommand.ExecuteAsync();
        Assert.Equal(3, watch.Orders.Count);

        watch.Publish(null);
        Assert.False(_model.IsVisible);
    }

    [Fact]
    public void LateNotice_FromAnEarlierWatch_IsIgnored()
    {
        _model.Enter();
        var old = _player.Watches.Single();
        old.Publish(Playing);

        _model.Leave();
        Assert.True(old.IsDisposed);
        old.Publish(null);
        _model.Enter();
        var current = _player.Watches.Last();
        current.Publish(Playing with { Title = "Nocturno" });
        old.Publish(Playing);

        Assert.Equal("Spotify · Nocturno — Debussy", _model.NowPlaying);
    }

    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Clair de lune", "Debussy", "Spotify · Clair de lune — Debussy")]
    [InlineData("chrome.exe", "Clair de lune", "", "Chrome · Clair de lune")]
    [InlineData("Spotify.exe", "", "Debussy", "Spotify")]
    [InlineData("MSEdge", "Clair de lune", "Canal", "Edge · Clair de lune — Canal")]
    [InlineData("Editor.Reproductor_8wekyb3d8bbwe!App", "", "", "Otra app")]
    public void NowPlaying_ShowsOnlyWhatIsKnown(string appId, string title, string artist, string expected)
    {
        _model.Enter();
        _player.Watches.Single().Publish(Playing with { AppId = appId, Title = title, Artist = artist });

        Assert.Equal(expected, _model.NowPlaying);
    }

    [Theory]
    [InlineData(false, true, "Spotify.exe", "Chrome")]  // Empieza un vídeo con Spotify en pausa.
    [InlineData(true, true, "Chrome", "Chrome")]        // Suenan los dos: no salta de uno a otro.
    [InlineData(false, false, "Chrome", "Chrome")]      // Vídeo pausado: se puede reanudar.
    [InlineData(false, false, null, "Spotify.exe")]     // Al entrar con todo en pausa.
    public void Choose_FollowsWhatIsPlaying(bool spotifyPlays, bool chromePlays, string? followed, string expected) =>
        Assert.Equal(expected, MusicPlayerState.Choose([("Chrome", chromePlays), ("Spotify.exe", spotifyPlays)], followed, current: "Chrome"));

    [Fact]
    public async Task FailedOrder_DoesNotThrowAndCanBeRetried()
    {
        _model.Enter();
        var watch = _player.Watches.Single();
        watch.Publish(Playing);
        watch.Error = new TimeoutException();
        await _model.NextCommand.ExecuteAsync();

        watch.Error = null;
        await _model.NextCommand.ExecuteAsync();

        Assert.Equal(["next"], watch.Orders);
    }
}
