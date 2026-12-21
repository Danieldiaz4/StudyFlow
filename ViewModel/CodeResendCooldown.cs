using System.Diagnostics;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Espera entre envíos de un código por correo (60 s, la misma que aplica el servidor) con la cuenta atrás visible. La
/// usan «Recuperar la contraseña» y la tarjeta «Confirma tu correo» de «Cuenta».
/// <para>
/// El temporizador sale de <see cref="TimeProvider"/> (inyectable en las pruebas) y avisa una vez por segundo en el
/// contexto de la UI capturado en <see cref="Start"/> o <see cref="Resume"/>. <see cref="Suspend"/> lo libera al salir
/// de la página sin olvidar cuándo termina la espera; <see cref="Resume"/> lo vuelve a crear si todavía no ha terminado.
/// </para>
/// <para>
/// Con <see cref="Bind"/> la hora de fin se guarda en <see cref="CodeResendRegistry"/> (Singleton, solo en memoria) por
/// correo o cuenta y finalidad: al salir de la página y volver, o al abrirla de nuevo, la espera sigue donde estaba.
/// </para>
/// <para>
/// <b>Hilo:</b> no es seguro entre hilos. Se usa desde el hilo de la UI (lo llaman los ViewModels); los avisos del
/// temporizador se pasan a ese hilo. En Debug se comprueba que, si hay contexto de UI, todas las llamadas llegan desde
/// el mismo hilo.
/// </para>
/// </summary>
public sealed class CodeResendCooldown : IDisposable
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly TimeSpan _duration;
    private readonly CodeResendRegistry _registry;
    private string? _key;
    private SynchronizationContext? _uiContext;
    private int _uiThreadId;
    private ITimer? _timer;
    /// <summary>Identifica el temporizador vigente: un aviso de uno ya liberado se descarta.</summary>
    private object? _timerToken;
    private DateTimeOffset _endsAtUtc;
    private int _remainingSeconds;

    /// <param name="registry">Dónde se recuerda la hora de fin de cada clave; sin él, solo vive en esta instancia.</param>
    public CodeResendCooldown(TimeProvider time, CodeResendRegistry? registry = null, TimeSpan? duration = null)
    {
        _time = time;
        _registry = registry ?? new CodeResendRegistry();
        _duration = duration ?? DefaultDuration;
    }

    /// <summary>Cambia <see cref="RemainingSeconds"/> (siempre en el contexto de la UI).</summary>
    public event EventHandler? Changed;

    /// <summary>Segundos que faltan, redondeados hacia arriba; 0 sin espera.</summary>
    public int RemainingSeconds => _remainingSeconds;

    public bool IsActive => _remainingSeconds > 0;

    /// <summary>
    /// Pasa a la espera de <paramref name="key"/> (p. ej. <see cref="CodeResendRegistry.PasswordResetKey"/>), con la hora
    /// de fin que se recuerde de ella; null deja la instancia sin espera ni clave.
    /// </summary>
    public void Bind(string? key)
    {
        AssertUiThread();
        _key = key;
        _endsAtUtc = key is null ? default : _registry.GetEnd(key) ?? default;
        Resume();
    }

    /// <summary>Empieza (o reinicia) la espera completa tras un envío; con clave, la recuerda.</summary>
    public void Start()
    {
        AssertUiThread();
        _endsAtUtc = _time.GetUtcNow() + _duration;
        if (_key is not null) _registry.SetEnd(_key, _endsAtUtc);
        Resume();
    }

    /// <summary>
    /// Deja de mostrar la espera en esta instancia (p. ej. al cambiar de correo) y libera el temporizador. No borra la
    /// hora recordada: el servidor sigue aplicando su espera a esa clave.
    /// </summary>
    public void Reset()
    {
        AssertUiThread();
        _key = null;
        _endsAtUtc = default;
        StopTimer();
        Update();
    }

    /// <summary>Al volver a la página: recalcula lo que falta y, si sigue la espera, vuelve a avisar cada segundo.</summary>
    public void Resume()
    {
        _uiContext = SynchronizationContext.Current;
        _uiThreadId = Environment.CurrentManagedThreadId;
        StopTimer();
        Update();
        if (!IsActive) return;
        var token = new object();
        _timerToken = token;
        _timer = _time.CreateTimer(static state => ((TimerState)state!).Fire(), new TimerState(this, token), TickInterval, TickInterval);
    }

    /// <summary>Al salir de la página: libera el temporizador; la espera sigue contando por la hora de fin.</summary>
    public void Suspend() => StopTimer();

    public void Dispose() => StopTimer();

    private void OnTick(object token)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) Tick(token);
        else context.Post(static state => { var (owner, t) = ((CodeResendCooldown, object))state!; owner.Tick(t); }, (this, token));
    }

    private void Tick(object token)
    {
        AssertUiThread();
        if (!ReferenceEquals(token, _timerToken)) return;
        Update();
        if (!IsActive) StopTimer();
    }

    private void Update()
    {
        var left = _endsAtUtc - _time.GetUtcNow();
        var seconds = left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        if (seconds == _remainingSeconds) return;
        _remainingSeconds = seconds;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [Conditional("DEBUG")]
    private void AssertUiThread() =>
        Debug.Assert(_uiContext is null || Environment.CurrentManagedThreadId == _uiThreadId,
            "CodeResendCooldown se usa desde el hilo de la UI.");

    private void StopTimer()
    {
        _timerToken = null;
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Estado que recibe el temporizador: la espera y el token del temporizador que avisa.</summary>
    private sealed class TimerState(CodeResendCooldown owner, object token)
    {
        public void Fire() => owner.OnTick(token);
    }
}
