using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>
/// Conserva la sesión de estudio en curso (objetivo, cronómetro, modo y nota) aunque el usuario salga de la
/// pantalla de sesión. Cada cambio se guarda en SQLite para recuperarla si el sistema cierra la app.
/// En modo Pomodoro, las fases se deducen del cronómetro y los cambios de fase se avisan con notificaciones locales. En modo
/// Libre se puede fijar una duración: al cumplirse solo avisa y el tiempo sigue contando.
/// Con una sala de estudio activa (<paramref name="rooms"/>) no se puede iniciar una sesión local.
/// </summary>
public sealed class StudySessionService(DBManager db, TimeProvider time, IPomodoroAlertPlatformService alerts,
    ILogger<StudySessionService> logger, IAchievementService? achievements = null, ISharingSignals? sharing = null,
    IActiveRoomGate? rooms = null)
{
    internal static readonly TimeSpan NoteSaveDelay = TimeSpan.FromSeconds(1);
    /// <summary>En modo Libre, tiempo seguido de estudio tras el que se propone descansar.</summary>
    public static readonly TimeSpan BreakSuggestionAfter = TimeSpan.FromMinutes(40);

    /// <summary>Tiempo seguido en marcha tras el que se pregunta si se olvidó parar la sesión.</summary>
    public static readonly TimeSpan ForgottenAfter = TimeSpan.FromHours(4);
    /// <summary>Con una duración elegida, margen tras cumplirse antes de preguntarlo (nunca antes de <see cref="ForgottenAfter"/>).</summary>
    public static readonly TimeSpan ForgottenOvertime = TimeSpan.FromHours(1);

    /// <summary>Duración máxima que se puede elegir en modo Libre.</summary>
    public const int MaxFreeMinutes = 480;

    // Serializa las escrituras: cada una toma el estado actual, así la última siempre refleja el más reciente.
    private readonly SemaphoreSlim _persistLock = new(1, 1);
    // Igual con los avisos: cada llamada programa los del estado actual.
    private readonly SemaphoreSlim _alertsLock = new(1, 1);
    private bool _alertsScheduled;
    private bool? _scheduledOnTime;
    private bool? _lastSeenOnTime;
    private static readonly TimeSpan AlertHorizon = TimeSpan.FromHours(4);
    private TimeSpan _accumulated;
    // Tiempo de reloj (UTC), no monotónico: el reloj monotónico se detiene con el móvil bloqueado
    // y no sobrevive a un reinicio de la app.
    private DateTimeOffset? _runningSince;
    private DateTime _startedAtUtc;
    // Última vez que la persona dijo que seguía estudiando. Solo en memoria: al reabrir la app se vuelve a preguntar.
    private DateTimeOffset? _confirmedAt;
    // Fin del descanso de una sesión Libre en pausa. Solo en memoria: si la app se cierra, queda como una pausa normal.
    private DateTimeOffset? _breakEndsAt;
    private string _note = string.Empty;
    private Task? _restore;
    private CancellationTokenSource? _noteSaveCts;
    private Task _noteSave = Task.CompletedTask;

    public StudyGoal? Goal { get; private set; }
    public bool HasStarted { get; private set; }
    public bool IsRunning => _runningSince is not null;
    public bool IsFinishing { get; private set; }

    /// <summary>
    /// Se lanza al cambiar el objetivo, el estado del cronómetro o la nota. Varias pantallas de sesión pueden
    /// quedar abiertas (una por pestaña) y no siempre reciben <c>OnAppearing</c> al volver (Windows).
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>Nota de la sesión; si está iniciada, se guarda tras <see cref="NoteSaveDelay"/> sin cambios.</summary>
    public string Note
    {
        get => _note;
        set
        {
            if (_note == value) return;
            _note = value;
            if (HasStarted) ScheduleNoteSave();
            OnStateChanged();
        }
    }

    public TimeSpan Elapsed => _runningSince is { } since
        ? _accumulated + Since(since)
        : _accumulated;

    /// <summary>Tiempo seguido desde que se empezó o reanudó; cero en pausa.</summary>
    public TimeSpan Uninterrupted => _runningSince is { } since ? Since(since) : TimeSpan.Zero;

    /// <summary>
    /// Modo Libre sin límite con mucho tiempo seguido: conviene descansar. En Pomodoro los descansos ya van en los bloques y,
    /// con una duración elegida, el aviso es el del final.
    /// </summary>
    public bool ShouldSuggestBreak => Mode == SessionMode.Libre && FreeDuration is null && Uninterrupted >= BreakSuggestionAfter;

    /// <summary>Descanso en modo Libre: lo que queda (cero si ya terminó), o <c>null</c> si no se está descansando.</summary>
    public TimeSpan? BreakRemaining => _breakEndsAt is not { } end ? null
        : end > time.GetUtcNow() ? end - time.GetUtcNow() : TimeSpan.Zero;

    /// <summary>Inicio de la sesión en curso (UTC): también la identifica, porque no hay dos a la vez.</summary>
    public DateTime StartedAtUtc => _startedAtUtc;

    /// <summary>Cuándo se empezó o reanudó el cronómetro; <c>null</c> en pausa.</summary>
    public DateTimeOffset? RunningSince => _runningSince;

    /// <summary>Lleva tanto tiempo seguido en marcha que probablemente se olvidó pararla. Solo se pregunta: nunca se para sola.</summary>
    public bool MayBeForgotten
    {
        get
        {
            if (IsFinishing || _runningSince is not { } since) return false;
            if (_confirmedAt is { } confirmed && confirmed > since) return Since(confirmed) >= ForgottenAfter;
            var limit = FreeDuration is { } duration ? duration - _accumulated + ForgottenOvertime : ForgottenAfter;
            return Since(since) >= (limit > ForgottenAfter ? limit : ForgottenAfter);
        }
    }

    /// <summary>
    /// En Libre y sin pausas, el tiempo estudiado es justo el que va del inicio al final, así que basta con saber la hora a
    /// la que se terminó.
    /// </summary>
    public bool CanAdjustByEndTime => IsRunning && Mode == SessionMode.Libre && _accumulated == TimeSpan.Zero;

    public SessionMode Mode { get; private set; }

    /// <summary>Duración elegida en modo Libre, en minutos (también se conserva en Pomodoro); 0 = sin límite.</summary>
    public int FreeMinutes { get; private set; }

    /// <summary>Duración de la sesión en modo Libre; <c>null</c> sin límite o en Pomodoro.</summary>
    public TimeSpan? FreeDuration => Mode == SessionMode.Libre && FreeMinutes > 0 ? TimeSpan.FromMinutes(FreeMinutes) : null;

    /// <summary>
    /// Hora del próximo cambio que se avisa con la sesión como está: duración de Libre cumplida, cambio de bloque del
    /// Pomodoro o fin del descanso de Libre. <c>null</c> si no hay ninguno por delante.
    /// </summary>
    public DateTimeOffset? NextAlertAt
    {
        get
        {
            if (IsBreakPending) return _breakEndsAt;
            if (IsFinishing || _runningSince is not { } since) return null;
            var elapsed = Elapsed;
            if (Mode == SessionMode.Pomodoro) return since + (elapsed + Pomodoro.GetPosition(elapsed).Remaining - _accumulated);
            return FreeDuration > elapsed ? since + (FreeDuration - _accumulated) : null;
        }
    }

    /// <summary>Bloques de la sesión Pomodoro (también se conservan en modo Libre para volver a elegirlo).</summary>
    public PomodoroPlan Pomodoro { get; private set; } = PomodoroPlan.Default;

    /// <summary>Fase actual en modo Pomodoro; <c>null</c> en modo Libre.</summary>
    public PomodoroPosition? PomodoroPosition => Mode == SessionMode.Pomodoro ? Pomodoro.GetPosition(Elapsed) : null;

    /// <summary>Tiempo que cuenta como estudiado: todo en modo Libre; solo los bloques de estudio en Pomodoro.</summary>
    public TimeSpan Studied => StudiedOf(Elapsed);

    /// <summary>
    /// <c>true</c> si no se pudieron programar los avisos de fin de bloque (p. ej. sin permiso de notificaciones):
    /// los cambios de fase solo se verán con la app abierta.
    /// </summary>
    public bool AlertsUnavailable { get; private set; }

    /// <summary>Elige el modo y los bloques de la próxima sesión. No se puede cambiar con una sesión iniciada.</summary>
    public void SetMode(SessionMode mode, PomodoroPlan pomodoro)
    {
        if (HasStarted)
            throw new InvalidOperationException("No se puede cambiar el modo de una sesión iniciada.");
        if (Mode == mode && Pomodoro == pomodoro) return;
        Mode = mode;
        Pomodoro = pomodoro;
        OnStateChanged();
    }

    /// <summary>Elige la duración de la próxima sesión Libre (0 = sin límite). No se puede cambiar con una sesión iniciada.</summary>
    public void SetFreeMinutes(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, MaxFreeMinutes);
        if (HasStarted)
            throw new InvalidOperationException("No se puede cambiar la duración de una sesión iniciada.");
        if (FreeMinutes == minutes) return;
        FreeMinutes = minutes;
        OnStateChanged();
    }

    /// <summary>
    /// Recupera de la BD la sesión que estaba en curso al cerrarse la app. Solo consulta la primera vez;
    /// si falla, el siguiente intento vuelve a probar.
    /// </summary>
    public Task RestoreAsync()
    {
        if (_restore is null || _restore.IsFaulted) _restore = RestoreCoreAsync();
        return _restore;
    }

    /// <summary>Indica si se puede abrir este objetivo sin perder una sesión iniciada con otro.</summary>
    public bool CanSelect(StudyGoal goal) => !HasStarted || Goal?.Id == goal.Id;

    public void SelectGoal(StudyGoal goal)
    {
        if (Goal?.Id == goal.Id)
        {
            // Misma sesión: se usa la instancia recibida, que tiene los datos editados más recientes.
            Goal = goal;
            OnStateChanged();
            return;
        }
        if (HasStarted)
            throw new InvalidOperationException("Finaliza la sesión actual antes de cambiar de objetivo.");
        Goal = goal;
        Reset();
        OnStateChanged();
    }

    /// <summary>
    /// Olvida el objetivo elegido si no hay ninguna sesión iniciada (p. ej. tras restaurar una copia de seguridad,
    /// cuando ese objetivo puede no existir ya). Con una sesión iniciada no hace nada.
    /// </summary>
    public void ClearIdleGoal()
    {
        if (HasStarted || Goal is null) return;
        Goal = null;
        Reset();
        OnStateChanged();
    }

    /// <summary>
    /// Indica si se puede empezar una sesión nueva: hay un objetivo activo, ninguna sesión iniciada y la persona no está en
    /// una sala de estudio (<see cref="IsBlockedByRoom"/>).
    /// </summary>
    public bool CanStart => Goal is { IsActive: true } && !HasStarted && !IsBlockedByRoom;

    /// <summary>
    /// La persona está en una sala de estudio: no se puede iniciar una sesión local («Estás en una sala de estudio»). El
    /// estudio de la sala se guarda al salir de ella o al terminar.
    /// </summary>
    public bool IsBlockedByRoom => rooms?.HasActiveRoom == true;

    /// <summary>
    /// Lo llama <see cref="RoomsService"/> cuando cambia si hay sala activa: lanza <see cref="StateChanged"/> para que las
    /// pantallas vuelvan a leer <see cref="CanStart"/>. Puede llegar desde cualquier hilo.
    /// </summary>
    public void NotifyRoomStateChanged() => OnStateChanged();

    /// <summary>
    /// Inicia el cronómetro al momento y después guarda la sesión en la BD. El objetivo pasa a «en progreso»
    /// con su primera sesión (la BD lo guarda junto a la sesión en curso).
    /// </summary>
    public Task StartAsync()
    {
        if (!CanStart || Goal is not { } goal) return Task.CompletedTask;
        var now = time.GetUtcNow();
        _startedAtUtc = now.UtcDateTime;
        HasStarted = true;
        _runningSince = now;
        if (goal.Status == GoalStatus.PorEmpezar) goal.Status = GoalStatus.EnProgreso;
        OnStateChanged();
        return SaveStateAsync();
    }

    /// <summary>Pausa o reanuda al momento y después guarda el cambio en la BD y actualiza los avisos.</summary>
    public Task TogglePauseAsync()
    {
        if (!HasStarted || IsFinishing) return Task.CompletedTask;
        if (IsRunning) Pause(); else Resume();
        OnStateChanged();
        return SaveStateAsync();
    }

    /// <summary>
    /// Pausa una sesión Libre para descansar los minutos de descanso elegidos en Pomodoro (5 por defecto). El descanso no
    /// cuenta como estudio y termina al reanudar; al acabar su tiempo solo se avisa.
    /// </summary>
    public Task StartBreakAsync()
    {
        if (!IsRunning || IsFinishing || Mode != SessionMode.Libre) return Task.CompletedTask;
        Pause();
        _breakEndsAt = time.GetUtcNow() + Pomodoro.Break;
        OnStateChanged();
        return SaveStateAsync();
    }

    /// <summary>
    /// Guarda en la BD y reprograma los avisos. Solo propaga los errores de la BD: si fallan los avisos,
    /// la sesión sigue y se marca <see cref="AlertsUnavailable"/>.
    /// </summary>
    private Task SaveStateAsync() => Task.WhenAll(PersistAsync(), RefreshAlertsAsync());

    /// <summary>«Sigo estudiando»: no se vuelve a preguntar hasta pasado otro <see cref="ForgottenAfter"/>.</summary>
    public void ConfirmStillStudying()
    {
        if (!IsRunning) return;
        _confirmedAt = time.GetUtcNow();
        OnStateChanged();
    }

    /// <summary>Descarta la sesión en curso sin guardarla. Las tareas marcadas siguen en el objetivo.</summary>
    public async Task DiscardAsync()
    {
        if (!HasStarted || IsFinishing) return;
        IsFinishing = true;
        CancelNoteSave();
        await _persistLock.WaitAsync();
        try
        {
            await db.DeleteActiveSessionAsync();
            Reset();
        }
        catch
        {
            IsFinishing = false;
            ScheduleNoteSave();
            throw;
        }
        finally
        {
            _persistLock.Release();
        }
        OnStateChanged();
        await RefreshAlertsAsync();
    }

    /// <summary>
    /// Corrige a la baja una sesión del historial. Falso si ya no existe o no dura más que <paramref name="studied"/>. Los
    /// logros conseguidos se conservan; los retos reciben el tiempo corregido.
    /// </summary>
    public async Task<bool> ReduceSavedAsync(string sessionId, TimeSpan studied)
    {
        if (!await db.ReduceSessionDurationAsync(sessionId, (int)studied.TotalSeconds)) return false;
        NotifyHistoryCorrected();
        return true;
    }

    /// <summary>Borra una sesión del historial, con las mismas consecuencias que <see cref="ReduceSavedAsync"/>.</summary>
    public async Task DeleteSavedAsync(string sessionId)
    {
        await db.DeleteSessionAsync(sessionId);
        NotifyHistoryCorrected();
    }

    private void NotifyHistoryCorrected()
    {
        try { sharing?.RequestFlush(); }
        catch (Exception ex) { logger.LogWarning(ex, "No se pudo pedir la sincronización tras corregir el historial."); }
    }

    /// <summary>Termina la sesión y la guarda en el historial.</summary>
    /// <param name="adjusted">Tiempo estudiado indicado por la persona; nunca se guarda más que el medido.</param>
    public async Task<StudySession> FinishAsync(TimeSpan? adjusted = null)
    {
        if (Goal is null || !HasStarted || IsFinishing)
            throw new InvalidOperationException("No hay ninguna sesión en curso.");

        var (accumulated, runningSince) = (_accumulated, _runningSince);
        Pause();
        IsFinishing = true;
        CancelNoteSave();
        var studied = StudiedOf(_accumulated);
        if (adjusted < studied) studied = adjusted.Value;
        var session = new StudySession
        {
            GoalId = Goal.Id,
            StartedAtUtc = _startedAtUtc,
            DurationSeconds = Math.Max(0, (int)studied.TotalSeconds),
            Notes = string.IsNullOrWhiteSpace(Note) ? null : Note.Trim()
        };
        await _persistLock.WaitAsync();
        try
        {
            await db.FinishActiveSessionAsync(session);
            Reset();
        }
        catch
        {
            IsFinishing = false;
            // Como estaba, sin contarlo como una reanudación: se sigue sabiendo desde cuándo está en marcha.
            (_accumulated, _runningSince) = (accumulated, runningSince);
            // Se canceló al empezar a finalizar: la nota vuelve a quedar pendiente de guardar.
            ScheduleNoteSave();
            OnStateChanged();
            throw;
        }
        finally
        {
            _persistLock.Release();
        }
        OnStateChanged();
        await RefreshAlertsAsync();
        // El guardado ya está confirmado y la sesión restablecida: los avisos nunca deben simular un fallo de Finish.
        await AnnounceFinishedSessionAsync(session);
        return session;
    }

    /// <summary>
    /// Avisos tras guardar una sesión en el historial (también las de una sala de estudio): evaluación de logros y capa social
    /// (meta semanal y, a través de <see cref="ISharingSignals"/>, la sincronización de retos). Nunca lanza.
    /// </summary>
    public async Task AnnounceFinishedSessionAsync(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (achievements is not null)
        {
            try { await achievements.EvaluateAsync(); }
            catch (Exception ex) { logger.LogWarning(ex, "Queda pendiente la evaluación de logros tras finalizar la sesión."); }
        }
        // Compartir automático de la meta semanal: vuelve al momento y trabaja en segundo plano.
        if (sharing is not null)
        {
            try { sharing.StudySessionFinished(session); }
            catch (Exception ex) { logger.LogWarning(ex, "No se pudo avisar a la capa social del fin de la sesión."); }
        }
    }

    /// <summary>Espera al guardado pendiente de la nota.</summary>
    internal Task WhenNoteSavedAsync() => _noteSave;

    private async Task RestoreCoreAsync()
    {
        await RestoreFromDatabaseAsync();
        await RestoreRoomGateAsync();
        // Los avisos de antes del cierre pueden haber vencido, quedarse cortos o sobrar (la app se cerró al
        // finalizar, o se borró el objetivo): se reprograman o se cancelan siempre. Sin pedir permisos al arrancar.
        _alertsScheduled = true;
        await RefreshAlertsAsync(requestPermission: false);
    }

    private async Task RestoreFromDatabaseAsync()
    {
        // Con el lock de escritura: si mientras tanto se inicia otra sesión, no se pisa ni se borra.
        await _persistLock.WaitAsync();
        try
        {
            if (HasStarted) return;
            var active = await db.GetActiveSessionAsync();
            if (active is null || HasStarted) return;
            var goal = await db.GetGoalAsync(active.GoalId);
            if (HasStarted) return;
            if (goal is null)
            {
                // El objetivo ya no existe: la sesión no se puede asociar a nada.
                await db.DeleteActiveSessionAsync();
                return;
            }
            Apply(active, goal);
            OnStateChanged();
        }
        finally
        {
            _persistLock.Release();
        }
    }

    /// <summary>
    /// Fija la compuerta de salas con la fila guardada sin crear <see cref="RoomsService"/>: tras reiniciar la app, «Iniciar»
    /// queda bloqueado desde la primera restauración aunque el servicio de salas aún no exista. Si la lectura falla, la
    /// compuerta queda como estaba (la fijará el servicio de salas al cargar).
    /// </summary>
    private async Task RestoreRoomGateAsync()
    {
        if (rooms is null) return;
        bool hasRoom;
        try
        {
            hasRoom = await db.GetActiveRoomSessionAsync() is not null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo comprobar si hay una sala de estudio guardada.");
            return;
        }
        if (rooms.InitializeFromStorage(hasRoom)) OnStateChanged();
    }

    private void Apply(ActiveStudySession active, StudyGoal goal)
    {
        Mode = active.Mode == SessionMode.Pomodoro ? SessionMode.Pomodoro : SessionMode.Libre;
        if (Mode == SessionMode.Pomodoro)
            Pomodoro = PomodoroPlan.IsValid(active.PomodoroStudyMinutes, active.PomodoroBreakMinutes)
                ? new PomodoroPlan(active.PomodoroStudyMinutes, active.PomodoroBreakMinutes)
                : PomodoroPlan.Default;
        else
            FreeMinutes = active.FreeMinutes is >= 1 and <= MaxFreeMinutes ? active.FreeMinutes : 0;
        Goal = goal;
        _startedAtUtc = DateTime.SpecifyKind(active.StartedAtUtc, DateTimeKind.Utc);
        _accumulated = TimeSpan.FromTicks(active.AccumulatedTicks);
        _runningSince = active.RunningSinceUtc is { } since
            ? new DateTimeOffset(DateTime.SpecifyKind(since, DateTimeKind.Utc))
            : null;
        _note = active.Notes ?? string.Empty;
        HasStarted = true;
        IsFinishing = false;
    }

    private async Task PersistAsync()
    {
        await _persistLock.WaitAsync();
        try
        {
            // Si la sesión terminó mientras se esperaba, FinishAsync ya borró el registro.
            if (!HasStarted || Goal is null) return;
            await db.SaveActiveSessionAsync(new ActiveStudySession
            {
                GoalId = Goal.Id,
                StartedAtUtc = _startedAtUtc,
                AccumulatedTicks = _accumulated.Ticks,
                RunningSinceUtc = _runningSince?.UtcDateTime,
                Notes = _note,
                Mode = Mode,
                PomodoroStudyMinutes = Pomodoro.StudyMinutes,
                PomodoroBreakMinutes = Pomodoro.BreakMinutes,
                FreeMinutes = FreeMinutes
            });
        }
        finally
        {
            _persistLock.Release();
        }
    }

    /// <summary>
    /// Al pasar la app a segundo plano: programa los avisos desde ahora, para cubrir el mayor tiempo posible
    /// sin la app abierta. No pide permisos.
    /// </summary>
    public Task OnAppStoppedAsync() =>
        HasPendingAlerts ? RefreshAlertsAsync(requestPermission: false) : Task.CompletedTask;

    /// <summary>
    /// Al abrir la pantalla de sesión o volver a primer plano: reprograma los avisos si se programaron sin alarmas
    /// exactas y ahora se permiten, o si fallaron (p. ej. se concedió el permiso en Ajustes). No pide permisos.
    /// Si cambió el permiso de alarmas exactas, lanza <see cref="StateChanged"/> para que las pantallas lo vuelvan a leer.
    /// </summary>
    public async Task RefreshAlertsIfStaleAsync()
    {
        if (!alerts.IsSupported) return;
        var onTime = alerts.CanAlertOnTime;
        if (HasPendingAlerts && (AlertsUnavailable || _scheduledOnTime != onTime))
            await RefreshAlertsAsync(requestPermission: false);
        if (_lastSeenOnTime == onTime) return;
        _lastSeenOnTime = onTime;
        OnStateChanged();
    }

    private bool IsBreakPending => BreakRemaining > TimeSpan.Zero && !IsFinishing;

    private bool IsPomodoroRunning => Mode == SessionMode.Pomodoro && IsRunning && !IsFinishing;

    private bool IsFreeCountdownRunning => IsRunning && !IsFinishing && FreeDuration > Elapsed;

    private bool HasPendingAlerts => IsPomodoroRunning || IsFreeCountdownRunning || IsBreakPending;

    /// <summary>Avisos de unas <see cref="AlertHorizon"/> horas, entre 2 y el máximo que admite la plataforma.</summary>
    internal int ScheduledAlertCount =>
        Math.Clamp((int)Math.Ceiling(AlertHorizon / (Pomodoro.Study + Pomodoro.Break)) * 2, 2, alerts.MaxAlerts);

    /// <summary>
    /// Programa los próximos cambios de fase si hay una sesión Pomodoro en marcha, o el fin de la duración o del descanso de
    /// una sesión Libre; si no, quita los avisos.
    /// Nunca lanza: sin avisos, la sesión sigue igual.
    /// </summary>
    private async Task RefreshAlertsAsync(bool requestPermission = true)
    {
        if (!alerts.IsSupported) return;
        await _alertsLock.WaitAsync();
        try
        {
            if (HasPendingAlerts)
            {
                _alertsScheduled = true;
                _scheduledOnTime = alerts.CanAlertOnTime;
                await alerts.ScheduleAsync(IsPomodoroRunning ? BuildAlerts() : IsBreakPending ? BuildBreakAlert() : BuildFreeAlert(), requestPermission);
            }
            else if (_alertsScheduled)
            {
                _alertsScheduled = false;
                await alerts.CancelAsync();
            }
            SetAlertsUnavailable(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudieron programar los avisos de la sesión.");
            SetAlertsUnavailable(true);
        }
        finally
        {
            _alertsLock.Release();
        }
    }

    private List<PomodoroAlert> BuildBreakAlert() => _breakEndsAt is { } end
        ? [new PomodoroAlert(end, AppResources.StudySession_AlertBreakEndTitle, AppResources.StudySession_AlertFreeBreakEndMessage)]
        : [];

    private List<PomodoroAlert> BuildFreeAlert() => NextAlertAt is { } end
        ? [new PomodoroAlert(end, AppResources.Session_TimeUp, string.Format(CultureInfo.CurrentCulture,
            AppResources.StudySession_AlertTimeUpMessage, StudyStatsService.FormatDuration(FreeMinutes)))]
        : [];

    private List<PomodoroAlert> BuildAlerts()
    {
        var now = time.GetUtcNow();
        var elapsed = Elapsed;
        return [.. Pomodoro.GetUpcomingTransitions(elapsed, ScheduledAlertCount).Select(t =>
            t.EndingPhase == PomodoroPhase.Estudio
                ? new PomodoroAlert(now + (t.At - elapsed),
                    string.Format(CultureInfo.CurrentCulture, AppResources.StudySession_AlertBlockDoneTitle, t.Block),
                    string.Format(CultureInfo.CurrentCulture, AppResources.StudySession_AlertBlockDoneMessage, Pomodoro.BreakMinutes))
                : new PomodoroAlert(now + (t.At - elapsed), AppResources.StudySession_AlertBreakEndTitle,
                    string.Format(CultureInfo.CurrentCulture, AppResources.StudySession_AlertBreakEndMessage, t.Block + 1, Pomodoro.StudyMinutes)))];
    }

    private void SetAlertsUnavailable(bool value)
    {
        if (AlertsUnavailable == value) return;
        AlertsUnavailable = value;
        OnStateChanged();
    }

    /// <summary>Parte de <paramref name="elapsed"/> que cuenta como estudiada con el modo actual.</summary>
    public TimeSpan StudiedOf(TimeSpan elapsed) =>
        Mode == SessionMode.Pomodoro ? Pomodoro.GetPosition(elapsed).Studied : elapsed;

    private void ScheduleNoteSave()
    {
        CancelNoteSave();
        _noteSaveCts = new CancellationTokenSource();
        _noteSave = SaveNoteLaterAsync(_noteSaveCts.Token);
    }

    private async Task SaveNoteLaterAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(NoteSaveDelay, time, token);
            await PersistAsync();
        }
        catch (OperationCanceledException)
        {
            // Llegó otra pulsación o la sesión terminó: el siguiente guardado incluye la nota.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo guardar la nota de la sesión en curso.");
        }
    }

    private void CancelNoteSave()
    {
        _noteSaveCts?.Cancel();
        _noteSaveCts?.Dispose();
        _noteSaveCts = null;
    }

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void Pause()
    {
        if (_runningSince is not { } since) return;
        _accumulated += Since(since);
        _runningSince = null;
    }

    private void Resume()
    {
        _breakEndsAt = null;
        _runningSince ??= time.GetUtcNow();
    }

    // Nunca negativo, aunque el usuario atrase la hora del sistema.
    private TimeSpan Since(DateTimeOffset start)
    {
        var elapsed = time.GetUtcNow() - start;
        return elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
    }

    private void Reset()
    {
        CancelNoteSave();
        _accumulated = TimeSpan.Zero;
        _runningSince = null;
        _breakEndsAt = null;
        _confirmedAt = null;
        HasStarted = false;
        IsFinishing = false;
        _note = string.Empty;
    }
}
