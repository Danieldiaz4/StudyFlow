using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;

namespace StudyFlow.Services;

/// <summary>
/// Hace sonar el tono elegido en cada aviso de la sesión (<see cref="StudySessionService.NextAlertAt"/>), con cualquier
/// pantalla abierta y también con la ventana minimizada en Windows. En Android e iOS solo suena en primer plano: en segundo
/// plano avisa la notificación del sistema. Singleton creado al arrancar; un fallo de audio se registra y no afecta a la sesión.
/// </summary>
public sealed class SessionSoundService(StudySessionService session, SoundSettingsService settings,
    IAlertSoundPlatformService player, AppForeground foreground, TimeProvider time, ILogger<SessionSoundService> logger) : IDisposable
{
    /// <summary>
    /// Espera máxima entre comprobaciones: los temporizadores no cuentan el tiempo con el equipo suspendido y una espera
    /// única despertaría tarde.
    /// </summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);
    /// <summary>
    /// Retraso admitido, algo mayor que <see cref="MaxWait"/>: un aviso que vence con el equipo encendido siempre suena, y
    /// uno que venció hace más, con el equipo suspendido, ya es viejo y no suena.
    /// </summary>
    internal static readonly TimeSpan MaxDelay = MaxWait + TimeSpan.FromSeconds(2);

    private readonly Lock _sync = new();
    private ITimer? _timer;
    private DateTimeOffset? _due;
    // Evita repetir un aviso si el reloj del sistema se atrasa un poco justo después de sonar.
    private DateTimeOffset? _lastHandled;

    public void Start()
    {
        lock (_sync)
        {
            if (_timer is not null) return;
            _timer = time.CreateTimer(static state => ((SessionSoundService)state!).Update(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        session.StateChanged += OnSessionStateChanged;
        Update();
    }

    /// <summary>Reproduce el tono elegido («Probar» en Ajustes). Nunca lanza.</summary>
    public Task PlayAsync() => SoundSettingsService.FileName(settings.Sound) is { } file ? PlayFileAsync(file) : Task.CompletedTask;

    /// <summary>
    /// Confirma una pausa o una reanudación hecha sin ver la pantalla. Usa el volumen de los avisos y, si están en «Sin
    /// sonido», no suena. Nunca lanza.
    /// </summary>
    public Task PlayConfirmationAsync(bool isPaused) => settings.Sound == AlertSound.None ? Task.CompletedTask
        : PlayFileAsync(isPaused ? SoundSettingsService.PauseFile : SoundSettingsService.ResumeFile);

    private async Task PlayFileAsync(string file)
    {
        try
        {
            await player.PlayAsync(file, settings.Volume / 100d).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo reproducir el tono {File}.", file);
        }
    }

    public void Dispose()
    {
        session.StateChanged -= OnSessionStateChanged;
        lock (_sync)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => Update();

    // Primero atiende el aviso vencido (un cambio de estado puede llegar justo antes que el temporizador) y luego espera al siguiente.
    private void Update()
    {
        var play = false;
        lock (_sync)
        {
            if (_timer is null) return;
            var now = time.GetUtcNow();
            if (_due is { } due && now >= due)
            {
                play = due != _lastHandled && now - due <= MaxDelay && (player.PlaysInBackground || foreground.IsForegroundSince(due));
                _lastHandled = due;
            }
            _due = session.NextAlertAt;
            var wait = Timeout.InfiniteTimeSpan;
            if (_due is { } next)
            {
                // Un milisegundo de más: los temporizadores redondean hacia abajo.
                wait = next - now + TimeSpan.FromMilliseconds(1);
                if (wait > MaxWait) wait = MaxWait;
                else if (wait < TimeSpan.FromMilliseconds(1)) wait = TimeSpan.FromMilliseconds(1);
            }
            _timer.Change(wait, Timeout.InfiniteTimeSpan);
        }
        if (play) _ = PlayAsync();
    }
}
