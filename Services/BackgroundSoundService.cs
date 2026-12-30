using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;

namespace StudyFlow.Services;

/// <summary>Por qué no suena el fondo elegido.</summary>
public enum BackgroundSoundProblem
{
    None,
    /// <summary>El archivo se ha movido o borrado.</summary>
    FileMissing,
    Unplayable
}

/// <summary>
/// Sonido de fondo de la sesión. Suena solo con una pantalla de sesión abierta (<see cref="Enter"/> y <see cref="Leave"/>) y el
/// cronómetro en marcha: se para al pausar, finalizar o salir y vuelve al reanudar. Antes de cada aviso baja, para que el tono
/// se oiga, y después recupera su volumen. Sin fondo elegido no toca el audio. Un fallo se avisa en <see cref="Problem"/> y no
/// afecta a la sesión. Singleton: puede haber varias pantallas de sesión abiertas.
/// </summary>
public sealed class BackgroundSoundService(StudySessionService session, SoundSettingsService settings,
    IBackgroundSoundPlatformService player, TimeProvider time, ILogger<BackgroundSoundService> logger)
{
    /// <summary>Cuánto antes del aviso empieza a bajar el fondo.</summary>
    internal static readonly TimeSpan DuckLead = TimeSpan.FromSeconds(3);
    /// <summary>Cuánto sigue bajo después: el tono más largo dura 3 s.</summary>
    internal static readonly TimeSpan DuckTail = TimeSpan.FromSeconds(4);
    /// <summary>Parte del volumen que queda mientras suena el aviso.</summary>
    internal const double DuckLevel = 0.1;
    private static readonly TimeSpan DuckFade = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan VolumeFade = TimeSpan.FromMilliseconds(100);

    private readonly Lock _sync = new();
    private readonly HashSet<object> _screens = [];
    private ITimer? _timer;
    private BackgroundSoundSource? _current;
    private double _volume;
    private DateTimeOffset? _nextAlert;
    private DateTimeOffset? _lastAlert;
    private BackgroundSoundProblem _problem;
    private bool _isStopped;

    public bool IsSupported => player.IsSupported;

    public BackgroundSound Sound => settings.BackgroundSound;

    /// <summary>Nombre del último archivo elegido; vacío si no hay ninguno.</summary>
    public string FileName => Path.GetFileName(settings.BackgroundFile);

    public BackgroundSoundProblem Problem { get { lock (_sync) return _problem; } }

    /// <summary>Cambia <see cref="Problem"/>. Puede llegar desde cualquier hilo.</summary>
    public event EventHandler? ProblemChanged;

    /// <summary>
    /// Parado a mano: no suena aunque la sesión siga, y lo elegido se conserva. Vuelve al ponerlo, al elegir un sonido, al mover
    /// el volumen o al salir de la sesión.
    /// </summary>
    public bool IsStopped
    {
        get { lock (_sync) return _isStopped; }
        set
        {
            lock (_sync) _isStopped = value;
            Update();
        }
    }

    /// <summary>De 0 a 100, aparte del volumen de los avisos.</summary>
    public int Volume
    {
        get => settings.BackgroundVolume;
        set
        {
            settings.BackgroundVolume = value;
            lock (_sync) UpdateVolume(VolumeFade);
        }
    }

    /// <summary>Se abre una pantalla de sesión.</summary>
    public void Enter(object screen)
    {
        if (!player.IsSupported) return;
        lock (_sync)
        {
            if (!_screens.Add(screen) || _screens.Count > 1) return;
            _timer = time.CreateTimer(static state => ((BackgroundSoundService)state!).Update(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            session.StateChanged += OnSessionStateChanged;
            player.Failed += OnPlayerFailed;
        }
        Update();
    }

    /// <summary>Se deja la pantalla de sesión: sin ninguna abierta, el fondo se para.</summary>
    public void Leave(object screen)
    {
        lock (_sync)
        {
            if (!_screens.Remove(screen) || _screens.Count > 0) return;
            session.StateChanged -= OnSessionStateChanged;
            player.Failed -= OnPlayerFailed;
            _timer?.Dispose();
            _timer = null;
            _isStopped = false;
        }
        Update();
    }

    /// <summary>Elige el fondo y lo guarda. Con la sesión en marcha se oye al momento.</summary>
    /// <param name="filePath">Archivo nuevo; sin él se usa el último elegido.</param>
    public void Select(BackgroundSound sound, string? filePath = null)
    {
        if (filePath is not null) settings.BackgroundFile = filePath;
        settings.BackgroundSound = sound;
        lock (_sync)
        {
            // El mismo archivo otra vez: se vuelve a abrir, por si ya está en su sitio.
            if (_current is not null) player.Stop();
            _current = null;
            _isStopped = false;
        }
        SetProblem(BackgroundSoundProblem.None);
        Update();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => Update();

    private void OnPlayerFailed(object? sender, EventArgs e)
    {
        // Lo que falla sigue siendo lo elegido: se vuelve a intentar al reanudar.
        SetProblem(BackgroundSoundProblem.Unplayable);
    }

    private void Update()
    {
        BackgroundSoundSource? started = null;
        Task playing = Task.CompletedTask;
        lock (_sync)
        {
            var sound = settings.BackgroundSound;
            var wanted = _screens.Count > 0 && !_isStopped && session.IsRunning && !session.IsFinishing && sound != BackgroundSound.None;
            if (!wanted)
            {
                if (_current is not null) player.Stop();
                _current = null;
                _nextAlert = _lastAlert = null;
                _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }
            TrackAlerts();
            if (_current is null)
            {
                started = _current = new BackgroundSoundSource(sound, sound == BackgroundSound.File ? settings.BackgroundFile : null);
                _volume = TargetVolume();
                // Con el bloqueo tomado, para que una pausa inmediata llegue después. La carga va en segundo plano.
                playing = player.PlayAsync(started, _volume);
            }
            else UpdateVolume(DuckFade);
        }
        if (started is not null) _ = WatchStartAsync(started, playing);
    }

    private async Task WatchStartAsync(BackgroundSoundSource source, Task playing)
    {
        var problem = BackgroundSoundProblem.None;
        try
        {
            await playing.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo reproducir el sonido de fondo {Sound}.", source.Sound);
            problem = ex is FileNotFoundException ? BackgroundSoundProblem.FileMissing : BackgroundSoundProblem.Unplayable;
        }
        lock (_sync)
        {
            // Mientras se abría se pausó o se eligió otro.
            if (!ReferenceEquals(_current, source)) return;
        }
        SetProblem(problem);
    }

    private void SetProblem(BackgroundSoundProblem problem)
    {
        lock (_sync)
        {
            if (_problem == problem) return;
            _problem = problem;
        }
        ProblemChanged?.Invoke(this, EventArgs.Empty);
    }

    // Guarda el aviso que acaba de vencer y despierta al empezar a bajar, al vencer y al volver a subir. Las esperas son cortas
    // por lo mismo que en SessionSoundService: con el equipo suspendido los temporizadores no avanzan.
    private void TrackAlerts()
    {
        var now = time.GetUtcNow();
        if (_nextAlert is { } due && now >= due) _lastAlert = due;
        _nextAlert = settings.Sound == AlertSound.None ? null : session.NextAlertAt;
        var wait = Timeout.InfiniteTimeSpan;
        Wake(_nextAlert - DuckLead);
        Wake(_nextAlert);
        Wake(_lastAlert + DuckTail);
        _timer?.Change(wait, Timeout.InfiniteTimeSpan);

        void Wake(DateTimeOffset? at)
        {
            if (at is not { } moment || moment <= now) return;
            var left = moment - now + TimeSpan.FromMilliseconds(1);
            if (left > SessionSoundService.MaxWait) left = SessionSoundService.MaxWait;
            if (wait == Timeout.InfiniteTimeSpan || left < wait) wait = left;
        }
    }

    private void UpdateVolume(TimeSpan fade)
    {
        var target = TargetVolume();
        if (_current is null || target == _volume) return;
        _volume = target;
        player.SetVolume(target, fade);
    }

    private double TargetVolume()
    {
        var now = time.GetUtcNow();
        var ducked = now >= _nextAlert - DuckLead || (now >= _lastAlert && now < _lastAlert + DuckTail);
        return settings.BackgroundVolume / 100d * (ducked ? DuckLevel : 1);
    }
}
