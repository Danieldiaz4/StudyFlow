using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class SessionSoundServiceTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeAlertSoundPlatform _player = new();
    private readonly SoundSettingsService _settings = new(new FakePreferences());
    private readonly AppForeground _foreground;
    private readonly StudySessionService _session;
    private readonly SessionSoundService _sounds;

    public SessionSoundServiceTests()
    {
        _foreground = new AppForeground(_time);
        _session = CreateSession();
        _sounds = CreateSounds(_session);
    }

    public async ValueTask DisposeAsync()
    {
        _sounds.Dispose();
        await _database.DisposeAsync();
    }

    private StudySessionService CreateSession() =>
        new(_database.Db, _time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);

    private SessionSoundService CreateSounds(StudySessionService session)
    {
        var sounds = new SessionSoundService(session, _settings, _player, _foreground, _time, NullLogger<SessionSoundService>.Instance);
        sounds.Start();
        return sounds;
    }

    private async Task StartAsync(int freeMinutes)
    {
        var goal = new StudyGoal { Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal);
        _session.SelectGoal(goal);
        _session.SetFreeMinutes(freeMinutes);
        await _session.StartAsync();
    }

    /// <summary>Avanza el reloj de segundo en segundo, como con el equipo encendido.</summary>
    private void Run(TimeSpan amount)
    {
        for (var left = amount; left > TimeSpan.Zero; left -= TimeSpan.FromSeconds(1)) _time.Advance(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task FreeDuration_WithPause_PlaysOnceWhenTheTimeIsUp()
    {
        await StartAsync(25);
        Run(TimeSpan.FromMinutes(10));
        await _session.TogglePauseAsync();
        Run(TimeSpan.FromMinutes(30));
        await _session.TogglePauseAsync();
        Run(new TimeSpan(0, 14, 59));
        Assert.Empty(_player.Played);

        // La nota cambia el estado mientras tanto: ni lo adelanta ni lo repite.
        _session.Note = "Repasar";
        Run(TimeSpan.FromSeconds(1));
        _session.Note = "Repasar LINQ";
        Run(TimeSpan.FromMinutes(20));

        Assert.Equal([("alert_bell.wav", 0.7)], _player.Played);
        Assert.True(_session.IsRunning);
        // El guardado de la nota sigue en segundo plano: cerrar la BD a la vez tira el proceso de tests.
        await _session.WhenNoteSavedAsync();
    }

    [Fact]
    public async Task PomodoroBlocksAndFreeBreak_PlayAtEachChangeEvenIfTheAudioFails()
    {
        _player.Error = new InvalidOperationException("sin altavoces");
        _session.SetMode(SessionMode.Pomodoro, new PomodoroPlan(2, 1));
        await StartAsync(0);
        Run(TimeSpan.FromMinutes(6));
        Assert.Equal(4, _player.Played.Count);
        await _session.FinishAsync();

        _session.SetMode(SessionMode.Libre, new PomodoroPlan(2, 1));
        await _session.StartAsync();
        await _session.StartBreakAsync();
        Run(TimeSpan.FromMinutes(5));

        Assert.Equal(5, _player.Played.Count);
    }

    [Fact]
    public async Task ComputerSuspended_PlaysOnlyWhatExpiresAwake()
    {
        await StartAsync(25);
        // Suspendido 10 min y despierto antes del final: suena a su hora.
        _time.Advance(TimeSpan.FromMinutes(10));
        Run(new TimeSpan(0, 15, 0));
        Assert.Single(_player.Played);
        await _session.FinishAsync();

        // Venció con el equipo suspendido: no suena un aviso viejo.
        await _session.StartAsync();
        _time.Advance(TimeSpan.FromMinutes(26));
        Run(TimeSpan.FromMinutes(1));

        Assert.Single(_player.Played);
    }

    [Fact]
    public async Task RestoredSession_AlreadyExpired_DoesNotPlay()
    {
        await StartAsync(25);
        _sounds.Dispose();
        _time.Advance(new TimeSpan(0, 25, 1));

        var restored = CreateSession();
        using var sounds = CreateSounds(restored);
        await restored.RestoreAsync();
        Run(TimeSpan.FromMinutes(1));

        Assert.True(restored.IsRunning);
        Assert.Empty(_player.Played);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    public async Task OnMobile_PlaysOnlyIfForegroundWhenTheTimeWasUp(bool foreground, bool muted, int expected)
    {
        _player.PlaysInBackground = false;
        if (muted) _settings.Sound = AlertSound.None;
        var window = new object();
        _foreground.Enter(window);
        await StartAsync(1);
        if (!foreground) _foreground.Leave(window);
        // En segundo plano el sistema suspende la app: despierta al volver, con el aviso ya dado por la notificación.
        _time.Advance(TimeSpan.FromSeconds(foreground ? 60 : 62));
        _foreground.Enter(window);
        Run(TimeSpan.FromSeconds(5));

        Assert.Equal(expected, _player.Played.Count);
    }
}
