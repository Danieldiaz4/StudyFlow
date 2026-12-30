using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class BackgroundSoundServiceTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeBackgroundSoundPlatform _player = new();
    private readonly SoundSettingsService _settings = new(new FakePreferences());
    private readonly StudySessionService _session;
    private readonly BackgroundSoundService _background;
    private readonly object _screen = new();

    public BackgroundSoundServiceTests()
    {
        _session = new StudySessionService(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        _background = new BackgroundSoundService(_session, _settings, _player, _time, NullLogger<BackgroundSoundService>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private async Task StartAsync(int freeMinutes = 0)
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        _session.SelectGoal(goal);
        _session.SetFreeMinutes(freeMinutes);
        _background.Enter(_screen);
        await _session.StartAsync();
    }

    private void Run(TimeSpan amount)
    {
        for (var left = amount; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(1)) _time.Advance(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Background_PlaysOnlyWhileRunningOnAnOpenScreen()
    {
        _background.Select(BackgroundSound.Nature);
        await StartAsync();
        Assert.Equal(BackgroundSound.Nature, _player.Current?.Sound);

        await _session.TogglePauseAsync();
        Assert.Null(_player.Current);
        await _session.TogglePauseAsync();
        Assert.NotNull(_player.Current);

        // Salir de la pantalla con la sesión en marcha, con otra pantalla de sesión aún abierta y sin ninguna.
        var other = new object();
        _background.Enter(other);
        _background.Leave(_screen);
        Assert.NotNull(_player.Current);
        _background.Leave(other);
        Assert.Null(_player.Current);
        _background.Enter(_screen);
        Assert.NotNull(_player.Current);

        await _session.FinishAsync();
        Assert.Null(_player.Current);
    }

    [Fact]
    public async Task IsStopped_SilencesUntilPlayedVolumeMovedOrLeft()
    {
        _background.Select(BackgroundSound.Rain);
        await StartAsync();
        var model = new BackgroundSoundModel(_background, new FakeDialogService(), null, _ => Task.CompletedTask);

        model.ToggleCommand.Execute(null);
        Assert.Null(_player.Current);
        // Pausar y reanudar la sesión no lo vuelve a poner; mover el volumen, sí.
        await _session.TogglePauseAsync();
        await _session.TogglePauseAsync();
        Assert.Equal((null, true, true), (_player.Current, _session.IsRunning, model.HasSound));
        model.Volume = 20;
        Assert.Equal(BackgroundSound.Rain, _player.Current?.Sound);

        model.ToggleCommand.Execute(null);
        _background.Leave(_screen);
        _background.Enter(_screen);
        Assert.NotNull(_player.Current);
    }

    [Fact]
    public async Task NoBackgroundChosen_NeverTouchesTheAudio()
    {
        await StartAsync();
        await _session.TogglePauseAsync();
        await _session.TogglePauseAsync();
        await _session.FinishAsync();

        Assert.Equal(0, _player.Starts);
    }

    [Fact]
    public async Task FreeDuration_Background_DropsBeforeTheAlertAndRecovers()
    {
        _background.Select(BackgroundSound.Rain);
        _background.Volume = 50;
        await StartAsync(freeMinutes: 25);
        Run(new TimeSpan(0, 24, 55));
        Assert.Equal(0.5, _player.Volume);

        Run(TimeSpan.FromSeconds(3));
        Assert.Equal(0.05, _player.Volume, 3);
        // Sigue bajo mientras suena el tono.
        Run(TimeSpan.FromSeconds(4));
        Assert.Equal(0.05, _player.Volume, 3);
        Run(TimeSpan.FromSeconds(4));

        Assert.Equal(0.5, _player.Volume);
        Assert.Equal(1, _player.Starts);
    }

    [Fact]
    public async Task OwnFile_Missing_WarnsKeepsTheSessionAndRetriesOnResume()
    {
        _player.Error = new FileNotFoundException();
        _background.Select(BackgroundSound.File, Path.Combine("musica", "lluvia.mp3"));
        await StartAsync();
        Assert.Equal((BackgroundSoundProblem.FileMissing, "lluvia.mp3", true), (_background.Problem, _background.FileName, _session.IsRunning));
        // Escribir la nota no lo intenta en cada letra.
        _session.Note = "Repasar";
        Assert.Equal(1, _player.Starts);

        _player.Error = null;
        await _session.TogglePauseAsync();
        await _session.TogglePauseAsync();

        Assert.Equal(BackgroundSoundProblem.None, _background.Problem);
        Assert.Equal(BackgroundSound.File, _player.Current?.Sound);
    }

    [Theory]
    [InlineData(BackgroundSound.Rain)]
    [InlineData(BackgroundSound.Nature)]
    public void Ambient_KeepsItsLevelWithoutClippingAndJoinsItsPieces(BackgroundSound sound)
    {
        const int piece = AmbientSoundGenerator.SampleRate / 5 * AmbientSoundGenerator.Channels;
        var samples = new short[piece * 25];
        new AmbientSoundGenerator(sound, seed: 7).Fill(samples);

        // En tramos, como lo pide el reproductor, sale lo mismo que de una vez: no hay uniones.
        var pieces = new short[samples.Length];
        var generator = new AmbientSoundGenerator(sound, seed: 7);
        for (var i = 0; i < pieces.Length; i += piece) generator.Fill(pieces.AsSpan(i, piece));
        Assert.True(samples.AsSpan().SequenceEqual(pieces));

        var level = Math.Sqrt(samples.Average(sample => Math.Pow(sample / (double)short.MaxValue, 2)));
        var peak = samples.Max(sample => Math.Abs((int)sample));
        Assert.InRange(level, 0.06, 0.25);
        Assert.InRange(peak, 1, short.MaxValue - 1);
    }
}
