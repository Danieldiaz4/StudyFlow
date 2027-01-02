using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

public sealed class SessionViewModel : BaseViewModel, IQueryAttributable, ISessionHistoryHost
{
    public const string GoalParameter = "goal";
    /// <summary>
    /// Minutos del bloque planificado que se va a estudiar (de 1 a <see cref="StudySessionService.MaxFreeMinutes"/>). Se envía
    /// con parámetros de un solo uso: al volver a la página no debe pisar lo que la persona haya elegido después.
    /// </summary>
    public const string MinutesParameter = "minutes";
    private static readonly int[] FreeMinuteOptions = [25, 50, 90];
    // Valor inicial de «Otra» si no había duración elegida.
    private const int DefaultOtherMinutes = 60;
    private static readonly TimeSpan ClockInterval = TimeSpan.FromMilliseconds(500);

    private readonly DBManager _db;
    private readonly StudySessionService _session;
    private readonly PomodoroSettingsService _pomodoroSettings;
    private readonly IPomodoroAlertPlatformService _alerts;
    private readonly IDialogService _dialogs;
    private readonly IHapticService _haptics;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionViewModel> _logger;
    private readonly IAchievementService _achievements;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly CelebrationInbox _inbox;
    private readonly IKeyboardShortcutService _shortcuts;
    private readonly INavigationService _navigation;
    private readonly StudyStatsService _stats;
    private readonly SessionSoundService? _sounds;
    private readonly FocusSettingsService? _focusSettings;
    private FocusScene _scene;
    private CelebrationBatch? _celebration;
    // Último texto anunciado al lector de pantalla: el banner solo se anuncia al aparecer o al cambiar su contenido.
    private string? _announcedCelebration;
    private StudyGoal? _requestedGoal;
    // Minutos del bloque abierto desde Hoy y su objetivo: mandan sobre la duración recordada, sin guardarse, hasta que
    // empieza la sesión. El modo es Libre salvo que la persona elija uno.
    private (string GoalId, int Minutes)? _planned;
    private bool _modeChosen;
    private CancellationTokenSource? _clockCts;
    private SynchronizationContext? _uiContext;
    private string _elapsed = "00:00:00";
    // «999:59:59»: lo más largo que cabe en el cronómetro con la letra normal.
    private const int LongElapsedLength = 9;
    private bool _isLongElapsed;
    private bool _isVisible;
    private bool _isFocusMode;
    private bool _isBreak;
    private bool _isTimeUp;
    private BreakGuide _breakGuide;
    private string _breakMessage = string.Empty;
    // Restauraciones de sesión en curso (InitializeAsync puede solaparse); Iniciar espera a que no quede ninguna.
    private int _restoresInProgress;
    private bool _restoreFailed;
    private bool _canAlertOnTime = true;
    private string? _historyGoalId;
    private int _historyVersion;
    private int _historySeconds;
    private bool _isLoadingHistoryRows;
    private string _topicName = string.Empty;
    private double _goalProgress;
    private string _goalMinutes = string.Empty;
    private string _statusLabel = AppResources.Session_NotStarted;
    private string _blockLabel = string.Empty;
    private string _completedBlocksLabel = string.Empty;
    private bool _isSplitView;
    private bool _isHistoryExpanded;
    private bool _isSummaryVisible;
    private bool _animateSummary;
    private string _summaryMinutes = string.Empty;
    private string _summaryMinutesDescription = string.Empty;
    private SessionSummary? _summary;
    // Objetivo y día local de la sesión resumida: otro objetivo elegido u otro día cierran el resumen.
    private string? _summaryGoalId;
    private DateTime _summaryDay;
    private double _summaryWeekProgress;
    private int _summaryStreakDays;
    private int _summaryTasks;
    private static readonly StudySession[] NoSessions = [];
    // Última fase vista por el reloj (null fuera de una sesión Pomodoro): sirve para vibrar al cambiar de fase.
    private (int Block, PomodoroPhase Phase)? _lastPhase;

    // Descansos en modo Libre: propuesta tras mucho tiempo seguido, descanso en marcha y descanso terminado.
    private enum BreakGuide { None, Suggested, Resting, Over }

    public ObservableCollection<StudySession> History { get; } = [];
    public override bool IsEmpty => History.Count == 0;
    public bool HasHistory => History.Count > 0;
    /// <summary>Ventana Expandida (≥ 1008): anillo a la izquierda y nota e historial a la derecha, siempre desplegado.</summary>
    public bool IsSplitView => _isSplitView;
    /// <summary>En móvil el historial se resume en una fila que despliega la lista.</summary>
    public bool IsHistoryExpanded
    {
        get => _isHistoryExpanded;
        private set { if (SetProperty(ref _isHistoryExpanded, value)) NotifyHistoryChanged(); }
    }
    public bool ShowHistoryRows => _isSplitView || IsHistoryExpanded;
    /// <summary>Filas que muestra la lista: el historial si está desplegado; si no, ninguna.</summary>
    public IReadOnlyList<StudySession> HistoryItems => ShowHistoryRows ? History : NoSessions;
    /// <summary>La fila del resumen solo despliega en móvil y con alguna sesión.</summary>
    public bool ShowHistoryToggle => HasHistory && !_isSplitView;
    /// <summary>Con filas debajo, la fila del resumen solo redondea las esquinas de arriba.</summary>
    public bool IsHistoryCardOpen => HasHistory && ShowHistoryRows;
    /// <summary>«3 sesiones · 1 h 20 min» o, sin sesiones, «Aún no hay sesiones para este objetivo.».</summary>
    public string HistorySummary
    {
        get
        {
            if (!HasHistory) return AppResources.Session_HistoryEmpty;
            var total = StudyStatsService.FormatDuration(StudyStatsService.ToMinutes(_historySeconds));
            return History.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, AppResources.Session_HistorySummaryOne, total)
                : string.Format(CultureInfo.CurrentCulture, AppResources.Session_HistorySummaryOther, History.Count, total);
        }
    }
    public string HistoryRowDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Session_HistoryRowDescription, HistorySummary);
    public string GoalTitle => _session.Goal?.Title ?? AppResources.Session_ChooseGoal;
    /// <summary>
    /// Cronómetro grande: tiempo de la sesión en Libre sin límite; cuenta atrás con duración («+02:15» al pasarse) y de la
    /// fase en Pomodoro.
    /// </summary>
    public string Elapsed
    {
        get => _elapsed;
        private set
        {
            if (SetProperty(ref _elapsed, value)) IsLongElapsed = value.Length > LongElapsedLength;
        }
    }
    /// <summary>
    /// Más de 999 h («1000:00:00»): no cabe en el ancho fijo del cronómetro y la vista reduce la letra. Solo avisa
    /// al cruzar el límite, no en cada tic.
    /// </summary>
    public bool IsLongElapsed { get => _isLongElapsed; private set => SetProperty(ref _isLongElapsed, value); }
    public string TopicName { get => _topicName; private set => SetProperty(ref _topicName, value); }
    /// <summary>Minutos estudiados del objetivo (historial + sesión actual) respecto a los estimados, de 0 a 1.</summary>
    public double GoalProgress { get => _goalProgress; private set => SetProperty(ref _goalProgress, value); }
    /// <summary>«56 de 90 min».</summary>
    public string GoalMinutes { get => _goalMinutes; private set => SetProperty(ref _goalMinutes, value); }
    public bool IsPaused => HasStarted && !IsRunning;
    /// <summary>Libre: «En curso»/«Tiempo cumplido»/«En pausa»/«Sin empezar». Pomodoro: «Estudio»/«Descanso» en lugar de «En curso».</summary>
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public string Note
    {
        get => _session.Note;
        set { if (_session.Note != value) { _session.Note = value; OnPropertyChanged(); } }
    }
    public bool IsRunning => _session.IsRunning;
    public bool HasStarted => _session.HasStarted;
    public bool IsFocusMode
    {
        get => _isFocusMode;
        private set
        {
            if (!SetProperty(ref _isFocusMode, value)) return;
            OnPropertyChanged(nameof(ShowSessionDetails));
            NotifyScreen();
            BackgroundSound.Refresh();
        }
    }

    public bool ShowSessionDetails => !IsFocusMode;
    /// <summary>Reloj y Hoguera mantienen la pantalla encendida.</summary>
    public bool KeepScreenOn => IsFocusMode && IsRunning && !IsBlackScreen;
    /// <summary>En Negro la pantalla se puede apagar; solo se evita que el equipo se suspenda.</summary>
    public bool KeepSystemAwake => IsBlackScreen && IsRunning;
    /// <summary>Las vistas Negro y Hoguera solo existen en Windows; en el resto, el enfoque es el reloj.</summary>
    public bool ShowSceneSelector { get; }
    /// <summary>
    /// Vista del enfoque: la última elegida. Durante un descanso de Libre se ve el reloj, con la cuenta atrás, y al reanudar
    /// vuelve la elegida.
    /// </summary>
    public FocusScene Scene
    {
        get => _scene;
        private set
        {
            if (!SetProperty(ref _scene, value)) return;
            NotifyScreen();
            BackgroundSound.Refresh();
        }
    }
    public bool IsBlackScreen => IsFocusMode && Scene == FocusScene.Black;
    public RelayCommand<FocusScene> SelectSceneCommand { get; }
    /// <summary>Hoguera en movimiento aunque el sistema reduzca las animaciones; el botón solo sale en ese caso.</summary>
    public bool AnimateCampfire => _focusSettings?.AnimateCampfire == true;
    public string AnimateCampfireText => AnimateCampfire ? AppResources.Focus_CampfireStill : AppResources.Focus_CampfireAnimate;
    public RelayCommand ToggleCampfireCommand { get; }
    /// <summary>Sonido de fondo: qué suena y su volumen.</summary>
    public BackgroundSoundModel BackgroundSound { get; }
    /// <summary>Música de otra app (Spotify): qué suena, pausarla y pasar a la siguiente.</summary>
    public MusicPlayerModel MusicPlayer { get; }
    public bool IsBreak { get => _isBreak; private set => SetProperty(ref _isBreak, value); }
    public RelayCommand ToggleFocusCommand { get; }
    /// <summary>No se puede iniciar porque la persona está en una sala de estudio.</summary>
    public bool IsBlockedByRoom => !_session.HasStarted && _session.IsBlockedByRoom;
    public static string BlockedByRoomMessage => AppResources.Session_BlockedByRoom;
    // «Reanudar» solo tiene sentido con la sesión iniciada y en pausa.
    public string PauseButtonText => HasStarted && !IsRunning ? AppResources.Session_Resume : AppResources.Session_Pause;

    public bool IsPomodoro => _session.Mode == SessionMode.Pomodoro;
    /// <summary>El modo solo se elige antes de empezar; durante la sesión el selector se oculta.</summary>
    public bool CanChangeMode => !_session.HasStarted;
    public bool ShowPlanEditor => IsPomodoro && !HasStarted;
    /// <summary>Libre sin empezar: fila de la duración con «Cambiar».</summary>
    public bool ShowFreeDuration => !IsPomodoro && !HasStarted;
    /// <summary>«Duración: 50 min» o «Duración: sin límite».</summary>
    public string FreeDurationSummary => _session.FreeMinutes == 0 ? AppResources.Session_FreeDurationNone
        : string.Format(CultureInfo.CurrentCulture, AppResources.Session_FreeDuration, MinutesLabel(_session.FreeMinutes));
    /// <summary>Lo mismo para lectores de pantalla: «Duración: 50 minutos».</summary>
    public string FreeDurationDescription => _session.FreeMinutes == 0 ? AppResources.Session_FreeDurationNone
        : string.Format(CultureInfo.CurrentCulture, AppResources.Session_FreeDuration, StudyStatsService.FormatSpokenDuration(_session.FreeMinutes));
    /// <summary>Libre sin límite y sin empezar: dice cuándo se propondrá descansar. Con duración no se propone.</summary>
    public bool ShowFreeModeInfo => ShowFreeDuration && _session.FreeMinutes == 0;
    public string FreeModeInfo => string.Format(CultureInfo.CurrentCulture, AppResources.Session_FreeModeInfo,
        (int)StudySessionService.BreakSuggestionAfter.TotalMinutes);
    /// <summary>«Llevas 42 min seguidos…», «Descanso: quedan 04:32» o «Se acabó el descanso…». Vacío si no hay nada que decir.</summary>
    public string BreakMessage
    {
        get => _breakMessage;
        private set
        {
            if (!SetProperty(ref _breakMessage, value)) return;
            OnPropertyChanged(nameof(HasBreakMessage));
            OnPropertyChanged(nameof(ShowBreakGuide));
        }
    }
    public bool HasBreakMessage => _breakMessage.Length > 0;
    public bool CanTakeBreak => !IsPomodoro && IsRunning;
    public bool ShowBreakGuide => CanTakeBreak || HasBreakMessage;
    /// <summary>«Descansar 5 min»: los minutos de descanso elegidos en Pomodoro.</summary>
    public string TakeBreakText => string.Format(CultureInfo.CurrentCulture, AppResources.Session_TakeBreak, _session.Pomodoro.BreakMinutes);
    /// <summary>Tareas del objetivo; se pueden preparar antes de empezar.</summary>
    public SessionTasksModel Tasks { get; }
    public bool ShowTasks => ShowTimer && _session.Goal is { IsActive: true };
    /// <summary>«¿Se te olvidó parar?» tras muchas horas en marcha.</summary>
    public ForgottenSessionModel Forgotten { get; }
    /// <summary>«Ajustar tiempo» suelto: con la tarjeta de arriba a la vista, sobra.</summary>
    public bool ShowAdjustTime => HasStarted && !Forgotten.IsVisible;
    /// <summary>«•••» de una fila del historial: corregir la duración o borrarla.</summary>
    public ICommand SessionActionsCommand { get; }
    public bool ShowPomodoroProgress => IsPomodoro && HasStarted;
    /// <summary>«25 min de estudio · 5 min de descanso».</summary>
    public string PlanSummary => string.Format(CultureInfo.CurrentCulture, AppResources.Session_PlanSummary,
        _session.Pomodoro.StudyMinutes, _session.Pomodoro.BreakMinutes);
    public string PlanDescription =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Session_PlanDescription, _session.Pomodoro.StudyMinutes, _session.Pomodoro.BreakMinutes);
    /// <summary>«Bloque 2 · Estudio».</summary>
    public string BlockLabel { get => _blockLabel; private set => SetProperty(ref _blockLabel, value); }
    /// <summary>«1 bloque completado» / «3 bloques completados».</summary>
    public string CompletedBlocksLabel { get => _completedBlocksLabel; private set => SetProperty(ref _completedBlocksLabel, value); }
    public string StopwatchDescription => IsPomodoro ? AppResources.Session_StopwatchPomodoro
        : IsTimeUp ? AppResources.Session_StopwatchExtra
        : _session.FreeDuration is not null ? AppResources.Session_StopwatchRemaining
        : AppResources.Session_StopwatchFree;
    /// <summary>La duración elegida en Libre ya se cumplió: el cronómetro muestra el tiempo extra.</summary>
    public bool IsTimeUp
    {
        get => _isTimeUp;
        private set
        {
            if (!SetProperty(ref _isTimeUp, value)) return;
            OnPropertyChanged(nameof(StopwatchDescription));
            OnPropertyChanged(nameof(ShowAlertsUnavailable));
            OnPropertyChanged(nameof(ShowOnTimeHint));
        }
    }
    /// <summary>No se pudieron programar los avisos (p. ej. sin permiso de notificaciones).</summary>
    public bool ShowAlertsUnavailable => UsesAlerts && _alerts.IsSupported && _session.AlertsUnavailable;
    /// <summary>Android 12+ sin permiso de alarmas exactas: los avisos pueden retrasarse.</summary>
    public bool ShowOnTimeHint => UsesAlerts && _alerts.IsSupported && !_canAlertOnTime && !_session.AlertsUnavailable;
    // Avisan los bloques del Pomodoro y, en modo Libre, el fin de la duración y el de un descanso.
    private bool UsesAlerts => IsPomodoro || _session.BreakRemaining is not null || (_session.FreeDuration is not null && !IsTimeUp);

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand PauseCommand { get; }
    public AsyncRelayCommand FinishCommand { get; }
    public AsyncRelayCommand TakeBreakCommand { get; }
    public RelayCommand SelectFreeModeCommand { get; }
    public RelayCommand SelectPomodoroModeCommand { get; }
    public AsyncRelayCommand EditPomodoroPlanCommand { get; }
    public AsyncRelayCommand EditFreeDurationCommand { get; }
    public AsyncRelayCommand RequestOnTimeAlertsCommand { get; }
    public AsyncRelayCommand OpenProfileCommand { get; }
    public RelayCommand DismissCelebrationCommand { get; }
    public RelayCommand ToggleHistoryCommand { get; }
    public bool HasCelebration => _celebration is { Count: > 0 } batch
        && batch.Generation == _achievements.DataGeneration && !_restoreFailed && !_session.HasStarted;
    /// <summary>Símbolos de los logros del aviso (como mucho tres).</summary>
    public IReadOnlyList<CelebrationBadge> CelebrationBadges => HasCelebration ? AchievementCelebration.Badges(_celebration!) : [];
    public string CelebrationText => HasCelebration ? AchievementCelebration.Title(_celebration!) : string.Empty;
    /// <summary>Nombres de los logros del lote; con muchos, los primeros y una remisión al perfil.</summary>
    public string CelebrationDetail => HasCelebration ? AchievementCelebration.Detail(_celebration!) : string.Empty;

    /// <summary>
    /// Estado de resumen tras finalizar con éxito: sustituye al cronómetro y a la nota hasta «Hecho», «Otra sesión» o hasta
    /// que empiece otra sesión.
    /// </summary>
    public bool IsSummaryVisible
    {
        get => _isSummaryVisible;
        private set
        {
            if (!SetProperty(ref _isSummaryVisible, value)) return;
            OnPropertyChanged(nameof(ShowTimer));
            OnPropertyChanged(nameof(ShowTasks));
            AnotherSessionCommand.NotifyCanExecuteChanged();
        }
    }
    public bool ShowTimer => !_isSummaryVisible;
    /// <summary>
    /// Falso mientras se colocan los valores de antes de la sesión; verdadero al poner los de después, para que el anillo
    /// de la meta y la racha suban del valor anterior al nuevo (con «reducir movimiento», sin animación).
    /// </summary>
    public bool AnimateSummary { get => _animateSummary; private set => SetProperty(ref _animateSummary, value); }
    /// <summary>«25 min»: tiempo de estudio de la sesión guardada.</summary>
    public string SummaryMinutes { get => _summaryMinutes; private set => SetProperty(ref _summaryMinutes, value); }
    /// <summary>Lo mismo para lectores de pantalla: «25 minutos de estudio».</summary>
    public string SummaryMinutesDescription { get => _summaryMinutesDescription; private set => SetProperty(ref _summaryMinutesDescription, value); }
    public bool SummaryHasWeeklyGoal => _summary?.WeeklyGoalAfter is not null;
    /// <summary>Sin meta semanal, el total de la semana en texto: «Esta semana: 2 h 10 min».</summary>
    public bool SummaryShowWeekTotal => _summary is { WeeklyGoalAfter: null };
    /// <summary>Anillo de la meta semanal: primero el valor sin la sesión y después el valor con ella.</summary>
    public double SummaryWeekProgress { get => _summaryWeekProgress; private set => SetProperty(ref _summaryWeekProgress, value); }
    /// <summary>«45 / 300 min».</summary>
    public string SummaryWeekGoalLabel => _summary?.WeeklyGoalAfter?.ProgressLabel ?? string.Empty;
    /// <summary>«Faltan 4 h 15 min» o «Meta cumplida».</summary>
    public string SummaryWeekGoalRemaining => _summary?.WeeklyGoalAfter?.RemainingLabel ?? string.Empty;
    public string SummaryWeekGoalDescription => _summary?.WeeklyGoalAfter?.Description ?? string.Empty;
    public string SummaryWeekTotal => _summary is { } summary
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Session_SummaryWeekTotal,
            StudyStatsService.FormatDuration(StudyStatsService.ToMinutes(summary.WeekSeconds)))
        : string.Empty;
    /// <summary>Racha mostrada: la de antes de la sesión y, al animar, la nueva.</summary>
    public int SummaryStreakDays
    {
        get => _summaryStreakDays;
        private set { if (SetProperty(ref _summaryStreakDays, value)) OnPropertyChanged(nameof(SummaryStreakLabel)); }
    }
    public bool SummaryHasStreak => _summary is { StreakDays: > 0 };
    /// <summary>«4 días de racha».</summary>
    public string SummaryStreakLabel => string.Format(CultureInfo.CurrentCulture,
        _summaryStreakDays == 1 ? AppResources.Main_StreakChip_One : AppResources.Main_StreakChip_Other, _summaryStreakDays);
    /// <summary>Hoy es el primer día que suma: «+1» junto a la racha.</summary>
    public bool SummaryStreakIncreased => _summary is { StreakIncreased: true };
    public bool SummaryHasTasks => _summaryTasks > 0;
    /// <summary>«3 tareas completadas».</summary>
    public string SummaryTasksLabel => _summaryTasks == 1
        ? AppResources.Session_SummaryTasksOne
        : string.Format(CultureInfo.CurrentCulture, AppResources.Session_SummaryTasksOther, _summaryTasks);
    /// <summary>El objetivo tiene duración estimada: el resumen muestra «x de y min» con su barra.</summary>
    public bool HasGoalProgress => _session.Goal is { EstimatedMinutes: > 0 };

    public AsyncRelayCommand SummaryDoneCommand { get; }
    public AsyncRelayCommand AnotherSessionCommand { get; }

    public SessionViewModel(DBManager db, StudySessionService session, PomodoroSettingsService pomodoroSettings,
        IPomodoroAlertPlatformService alerts, IDialogService dialogs, IHapticService haptics, TimeProvider time,
        ILogger<SessionViewModel> logger, IAchievementService achievements, INavigationService navigation,
        IAccessibilityAnnouncer announcer, CelebrationInbox inbox, IKeyboardShortcutService shortcuts, StudyStatsService stats,
        SessionSoundService? sounds = null, FocusSettingsService? focusSettings = null, IFocusScreenPlatformService? focusScreen = null,
        BackgroundSoundService? backgroundSound = null, IFilePicker? filePicker = null,
        IMusicPlayerPlatformService? musicPlayer = null)
    {
        _sounds = sounds;
        _focusSettings = focusSettings;
        ShowSceneSelector = focusSettings is not null && focusScreen?.IsSupported == true;
        BackgroundSound = new BackgroundSoundModel(backgroundSound, dialogs, filePicker, OnUnexpectedErrorAsync);
        MusicPlayer = new MusicPlayerModel(musicPlayer, logger);
        SelectSceneCommand = new RelayCommand<FocusScene>(SelectScene);
        ToggleCampfireCommand = new RelayCommand(() =>
        {
            if (_focusSettings is null) return;
            _focusSettings.AnimateCampfire = !_focusSettings.AnimateCampfire;
            OnPropertyChanged(nameof(AnimateCampfire));
            OnPropertyChanged(nameof(AnimateCampfireText));
        });
        _navigation = navigation;
        _stats = stats;
        _announcer = announcer;
        _inbox = inbox;
        _shortcuts = shortcuts;
        _db = db;
        _session = session;
        _pomodoroSettings = pomodoroSettings;
        _alerts = alerts;
        _dialogs = dialogs;
        _haptics = haptics;
        _time = time;
        _logger = logger;
        _achievements = achievements;
        Tasks = new SessionTasksModel(db, time, logger);
        // Las casillas recién marcadas se guardan antes: al ajustar el tiempo, la sesión termina en otra página.
        Forgotten = new ForgottenSessionModel(session, dialogs, navigation, time, OnUnexpectedErrorAsync, Tasks.FlushAsync, ApplySettings);
        SessionActionsCommand = new AsyncRelayCommand<StudySession>(ShowSessionActionsAsync, OnUnexpectedErrorAsync);
        TakeBreakCommand = new AsyncRelayCommand(TakeBreakAsync, OnUnexpectedErrorAsync, () => CanTakeBreak && !_session.IsFinishing);
        OpenProfileCommand = new AsyncRelayCommand(() => navigation.GoToAsync(ProfileViewModel.Route), OnUnexpectedErrorAsync);
        DismissCelebrationCommand = new RelayCommand(DismissCelebration);
        // La carga del historial añade las filas en bloque y notifica una sola vez al terminar (OnHistoryCountChanged).
        History.CollectionChanged += (_, _) => { if (!_isLoadingHistoryRows) OnHistoryCountChanged(); };
        ToggleHistoryCommand = new RelayCommand(() => IsHistoryExpanded = !IsHistoryExpanded, () => ShowHistoryToggle);
        StartCommand = new AsyncRelayCommand(StartAsync, OnUnexpectedErrorAsync, () => _session.CanStart && !IsRestoring && !_restoreFailed);
        PauseCommand = new AsyncRelayCommand(TogglePauseAsync, OnUnexpectedErrorAsync, () => _session.HasStarted && !_session.IsFinishing);
        ToggleFocusCommand = new RelayCommand(() => IsFocusMode = !IsFocusMode && HasStarted && _isVisible,
            () => HasStarted && _isVisible);
        FinishCommand = new AsyncRelayCommand(FinishAsync, OnUnexpectedErrorAsync, () => _session.HasStarted && !_session.IsFinishing);
        SelectFreeModeCommand = new RelayCommand(() => SelectMode(SessionMode.Libre), () => CanChangeMode);
        SelectPomodoroModeCommand = new RelayCommand(() => SelectMode(SessionMode.Pomodoro), () => CanChangeMode);
        EditPomodoroPlanCommand = new AsyncRelayCommand(EditPomodoroPlanAsync, OnUnexpectedErrorAsync, () => ShowPlanEditor);
        EditFreeDurationCommand = new AsyncRelayCommand(EditFreeDurationAsync, OnUnexpectedErrorAsync, () => ShowFreeDuration);
        RequestOnTimeAlertsCommand = new AsyncRelayCommand(_alerts.RequestOnTimeAlertsAsync, OnUnexpectedErrorAsync);
        // «Hecho» vuelve atrás, igual que Esc (BackShortcutHandler) y el botón atrás.
        SummaryDoneCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(".."), OnUnexpectedErrorAsync);
        AnotherSessionCommand = new AsyncRelayCommand(StartAnotherAsync, OnUnexpectedErrorAsync, () => IsSummaryVisible && StartCommand.CanExecute(null));
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue(GoalParameter, out var value) || value is not StudyGoal goal) return;
        _requestedGoal = goal;
        _planned = query.TryGetValue(MinutesParameter, out var minutes) && minutes is >= 1 and <= StudySessionService.MaxFreeMinutes
            ? (goal.Id, (int)minutes) : null;
        _modeChosen = false;
    }

    // La duración y el modo recordados, o los del bloque planificado si sigue siendo su objetivo.
    private void ApplySettings()
    {
        if (_session.HasStarted) return;
        var planned = _planned is { } block && block.GoalId == (_requestedGoal ?? _session.Goal)?.Id ? block.Minutes : (int?)null;
        _session.SetFreeMinutes(planned ?? _pomodoroSettings.FreeMinutes);
        _session.SetMode(planned is null || _modeChosen ? _pomodoroSettings.Mode : SessionMode.Libre, _pomodoroSettings.Plan);
    }

    /// <summary>La página avisa del ancho de la ventana: en Expandido el historial se ve siempre, a la derecha.</summary>
    public void SetWindowWidth(double width)
    {
        var split = AdaptiveBreakpoints.FromWidth(width) == WindowSizeClass.Expanded;
        if (split == _isSplitView) return;
        _isSplitView = split;
        OnPropertyChanged(nameof(IsSplitView));
        NotifyHistoryChanged();
    }

    private void OnHistoryCountChanged()
    {
        NotifyEmptyChanged();
        OnPropertyChanged(nameof(HasHistory));
        NotifyHistoryChanged();
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(ShowHistoryRows));
        OnPropertyChanged(nameof(HistoryItems));
        OnPropertyChanged(nameof(ShowHistoryToggle));
        OnPropertyChanged(nameof(IsHistoryCardOpen));
        OnPropertyChanged(nameof(HistorySummary));
        OnPropertyChanged(nameof(HistoryRowDescription));
        ToggleHistoryCommand.NotifyCanExecuteChanged();
    }

    public async Task InitializeAsync()
    {
        _isVisible = true;
        _uiContext = SynchronizationContext.Current;
        BackgroundSound.Enter();
        MusicPlayer.Enter();
        // Espacio, Ctrl+P y Ctrl+R actúan mientras la página está visible.
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _shortcuts.ShortcutInvoked += OnShortcutInvoked;
        // Mientras se comprueba no se puede iniciar. _restoreFailed conserva el valor de la carga anterior hasta
        // que termine esta: un banner sin cerrar no desaparece y reaparece al volver a la pantalla.
        // Es un contador y no un booleano: dos cargas solapadas (aparecer, ocultar, aparecer) no habilitan Iniciar
        // hasta que termina la última restauración.
        Interlocked.Increment(ref _restoresInProgress);
        StartCommand.NotifyCanExecuteChanged();
        AnotherSessionCommand.NotifyCanExecuteChanged();
        // Un resumen de otro día ya no cuadra con la racha ni con la semana: se vuelve al cronómetro.
        if (IsSummaryVisible && _time.GetLocalNow().Date != _summaryDay) HideSummary();
        ErrorMessage = null;
        try
        {
            // Antes de elegir objetivo: si la app se cerró con una sesión en curso, esa tiene prioridad.
            // Si no se pudo comprobar, no se elige otro objetivo: iniciarlo pisaría la sesión guardada.
            _restoreFailed = !await TryRestoreSessionAsync();
        }
        finally
        {
            Interlocked.Decrement(ref _restoresInProgress);
            StartCommand.NotifyCanExecuteChanged();
            AnotherSessionCommand.NotifyCanExecuteChanged();
        }
        // Una sesión iniciada conserva su modo; si no, se usa el último elegido.
        if (_session.HasStarted) _planned = null;
        ApplySettings();
        if (_requestedGoal is not null && !_restoreFailed)
        {
            if (!_session.CanSelect(_requestedGoal))
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, AppResources.Session_GoalInProgressError, _session.Goal?.Title);
            else
                _session.SelectGoal(_requestedGoal);
            _requestedGoal = null;
        }
        RefreshState();
        // Si se concedió el permiso de alarmas exactas o de notificaciones fuera de la app, se reprograman los avisos.
        await _session.RefreshAlertsIfStaleAsync();
        // La página pudo ocultarse mientras se restauraba.
        if (_isVisible)
        {
            // Se escucha al servicio mientras la página está visible: otra pantalla de sesión puede cambiarlo.
            _session.StateChanged -= OnSessionStateChanged;
            _session.StateChanged += OnSessionStateChanged;
            if (NeedsClock) StartClock();
        }
        await Task.WhenAll(LoadHistoryAsync(), Tasks.LoadAsync(_session.Goal?.Id));
        if (!_restoreFailed) await LoadCelebrationAsync();
    }

    /// <summary>Detiene el refresco del reloj mientras la pantalla no está visible; la sesión sigue en curso.</summary>
    public void Suspend()
    {
        _isVisible = false;
        IsFocusMode = false;
        BackgroundSound.Leave();
        MusicPlayer.Leave();
        ToggleFocusCommand.NotifyCanExecuteChanged();
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _session.StateChanged -= OnSessionStateChanged;
        StopClock();
    }

    private void SelectScene(FocusScene scene)
    {
        if (!ShowSceneSelector) return;
        _focusSettings!.Scene = scene;
        UpdateScene();
    }

    private void UpdateScene() =>
        Scene = ShowSceneSelector && _session.BreakRemaining is null ? _focusSettings!.Scene : FocusScene.Clock;

    private void NotifyScreen()
    {
        OnPropertyChanged(nameof(IsBlackScreen));
        OnPropertyChanged(nameof(KeepScreenOn));
        OnPropertyChanged(nameof(KeepSystemAwake));
    }

    private void OnShortcutInvoked(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut == KeyboardShortcut.GoBack && IsFocusMode)
        {
            e.Handled = true;
            IsFocusMode = false;
            return;
        }
        if (e.Shortcut == KeyboardShortcut.ToggleFocus && ToggleFocusCommand.CanExecute(null))
        {
            e.Handled = true;
            ToggleFocusCommand.Execute(null);
            return;
        }
        if (e.Shortcut is KeyboardShortcut.Pause or KeyboardShortcut.Resume)
        {
            // Siempre atendidos y sin alternar, para pulsarlos a ciegas. No pasan por PauseCommand: se bloquea mientras guarda
            // y se perdería un Ctrl+R pulsado justo después de Ctrl+P.
            e.Handled = true;
            if (HasStarted && IsRunning == (e.Shortcut == KeyboardShortcut.Pause)) _ = TogglePauseAsync();
            return;
        }
        if (e.Shortcut != KeyboardShortcut.TogglePause || !PauseCommand.CanExecute(null)) return;
        e.Handled = true;
        PauseCommand.Execute(null);
    }

    private async Task LoadHistoryAsync()
    {
        // Si se pide otra carga mientras tanto, esta se descarta para no mezclar historiales.
        var version = ++_historyVersion;
        _historyGoalId = _session.Goal?.Id;
        _historySeconds = 0;
        History.Clear();
        TopicName = string.Empty;
        UpdateClock();
        if (_session.Goal is not { } goal) return;
        IsBusy = true;
        try
        {
            var sessionsTask = _db.GetSessionsForGoalAsync(goal.Id);
            var topicTask = _db.GetTopicAsync(goal.TopicId);
            await Task.WhenAll(sessionsTask, topicTask);
            if (version != _historyVersion) return;
            var sessions = await sessionsTask;
            // Las sesiones nuevas se insertan arriba, así que la última fila no cambia mientras la lista no se vacíe.
            if (sessions.Count > 0) sessions[^1].IsLastInHistory = true;
            _historySeconds = sessions.Sum(s => s.DurationSeconds);
            _isLoadingHistoryRows = true;
            try
            {
                foreach (var session in sessions) History.Add(session);
            }
            finally
            {
                _isLoadingHistoryRows = false;
            }
            OnHistoryCountChanged();
            TopicName = (await topicTask)?.Name ?? string.Empty;
            UpdateClock();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cargar el historial del objetivo {GoalId}.", goal.Id);
            ErrorMessage = AppResources.Session_HistoryLoadError;
        }
        finally
        {
            if (version == _historyVersion) IsBusy = false;
        }
    }

    private async Task ShowSessionActionsAsync(StudySession? session)
    {
        if (session is null) return;
        var action = await SessionHistoryActions.RunAsync(_dialogs, _navigation, _session, session);
        if (action == SessionHistoryAction.None) return;
        // Las cifras del resumen dejan de cuadrar con el historial.
        HideSummary();
        // Al corregir, el historial se recarga al volver a la página.
        if (action == SessionHistoryAction.Deleted) await LoadHistoryAsync();
    }

    private async Task<bool> TryRestoreSessionAsync()
    {
        try
        {
            await _session.RestoreAsync();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo recuperar la sesión en curso.");
            ErrorMessage = AppResources.Session_RestoreError;
            return false;
        }
    }

    private void SelectMode(SessionMode mode)
    {
        // El comando ya se deshabilita con la sesión iniciada; se comprueba otra vez por si cambió desde otra pantalla.
        if (_session.HasStarted || _session.Mode == mode) return;
        _modeChosen = true;
        _session.SetMode(mode, _pomodoroSettings.Plan);
        // SetMode lanza StateChanged, que ya refresca la pantalla.
        _pomodoroSettings.SaveMode(mode);
    }

    private async Task EditPomodoroPlanAsync()
    {
        var plan = _session.Pomodoro;
        var study = await PromptMinutesAsync(AppResources.Session_StudyBlockTitle, AppResources.Session_StudyBlockMessage,
            plan.StudyMinutes, PomodoroPlan.MaxStudyMinutes, AppResources.Session_StudyBlockSubject);
        if (study is null) return;
        var rest = await PromptMinutesAsync(AppResources.Session_Break, AppResources.Session_BreakMessage,
            plan.BreakMinutes, PomodoroPlan.MaxBreakMinutes, AppResources.Session_BreakSubject);
        if (rest is null) return;
        // Mientras se escribía pudo empezar la sesión desde otra pantalla.
        if (_session.HasStarted) return;
        var saved = _pomodoroSettings.SavePlan(study.Value, rest.Value);
        _session.SetMode(SessionMode.Pomodoro, saved);
    }

    private async Task EditFreeDurationAsync()
    {
        var noLimit = AppResources.Session_NoLimit;
        var other = AppResources.Session_OtherDuration;
        var choice = await _dialogs.ChooseAsync(AppResources.Session_DurationTitle, AppResources.Common_Cancel, null,
            [noLimit, .. FreeMinuteOptions.Select(MinutesLabel), other]);
        if (choice is null) return;
        int minutes;
        if (choice == noLimit) minutes = 0;
        else if (choice != other) minutes = FreeMinuteOptions.First(option => MinutesLabel(option) == choice);
        else if (await PromptMinutesAsync(AppResources.Session_DurationTitle, AppResources.Session_FreeDurationMessage,
                     _session.FreeMinutes == 0 ? DefaultOtherMinutes : _session.FreeMinutes, StudySessionService.MaxFreeMinutes,
                     AppResources.Session_FreeDurationSubject) is { } custom) minutes = custom;
        else return;
        // Con el diálogo abierto pudo empezar la sesión desde otra pantalla.
        if (_session.HasStarted) return;
        // Lo elegido sustituye a los minutos del bloque; el modo Libre se mantiene al volver a la página.
        if (_planned is { } block) _planned = (block.GoalId, minutes);
        _pomodoroSettings.SaveFreeMinutes(minutes);
        _session.SetFreeMinutes(minutes);
    }

    // Siempre en minutos («90 min»), como se eligen.
    private static string MinutesLabel(int minutes) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.StudyStats_DurationMinutes, minutes);

    /// <summary>Pide unos minutos; devuelve <c>null</c> si se cancela, se deja vacío o el valor no es válido (tras avisar).</summary>
    private async Task<int?> PromptMinutesAsync(string title, string message, int current, int max, string subject)
    {
        var text = await _dialogs.PromptAsync(title, string.Format(CultureInfo.CurrentCulture, AppResources.Session_PromptRange, message, max),
            current.ToString(CultureInfo.CurrentCulture), keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (int.TryParse(text.Trim(), out var minutes) && minutes >= 1 && minutes <= max) return minutes;
        await _dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle,
            string.Format(CultureInfo.CurrentCulture, AppResources.Session_DurationRange, subject, max));
        return null;
    }

    private async Task StartAsync()
    {
        // El servicio cambia el estado al momento y después guarda: el reloj no espera a la BD.
        var wasStarted = _session.HasStarted;
        var saving = _session.StartAsync();
        if (!wasStarted && _session.HasStarted)
        {
            _planned = null;
            _haptics.Perform(HapticKind.Click);
        }
        RefreshState();
        StartClock();
        await SaveProgressAsync(saving);
    }

    private async Task TogglePauseAsync()
    {
        var wasRunning = _session.IsRunning;
        var saving = _session.TogglePauseAsync();
        if (_session.IsRunning != wasRunning) _haptics.Perform(HapticKind.Click);
        RefreshState();
        // Sin ver la pantalla, un tono confirma la pulsación.
        if (IsBlackScreen && _session.IsRunning != wasRunning) _ = _sounds?.PlayConfirmationAsync(isPaused: wasRunning);
        if (NeedsClock) StartClock(); else StopClock();
        await SaveProgressAsync(saving);
    }

    // El reloj sigue durante el descanso para mostrar la cuenta atrás.
    private bool NeedsClock => _session.IsRunning || _session.BreakRemaining is not null;

    private async Task TakeBreakAsync()
    {
        var saving = _session.StartBreakAsync();
        _haptics.Perform(HapticKind.Click);
        RefreshState();
        if (NeedsClock) StartClock();
        await SaveProgressAsync(saving);
    }

    // Si falla, la sesión sigue en memoria; solo se perdería si el sistema cierra la app.
    private async Task SaveProgressAsync(Task saving)
    {
        try
        {
            await saving;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar el progreso de la sesión.");
            ErrorMessage = AppResources.Session_SaveProgressError;
        }
    }

    private async Task FinishAsync()
    {
        StopClock();
        // Último aviso de logros ya anunciado antes de finalizar: si cambia, este fin de sesión trajo logros nuevos.
        var announcedBefore = _announcedCelebration;
        StudySession? saved = null;
        try
        {
            // Las casillas recién marcadas tienen que estar en la BD para quedar ligadas a esta sesión.
            await Tasks.FlushAsync();
            // FinishAsync marca IsFinishing antes de esperar: se refresca para bloquear Pausar mientras se guarda.
            var saving = _session.FinishAsync();
            RefreshState();
            saved = await saving;
            saved.IsLastInHistory = History.Count == 0;
            // Primero el total: el resumen del historial se recalcula al notificar la inserción.
            _historySeconds += saved.DurationSeconds;
            History.Insert(0, saved);
            // Solo con la sesión ya guardada: si falla, avisa el diálogo.
            _haptics.Perform(HapticKind.LongPress);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo guardar la sesión de estudio.");
            saved = null;
            await _dialogs.ShowAlertAsync(AppResources.StudyPlan_SaveFailedTitle, AppResources.Session_FinishFailed);
        }
        // Tras un bloque planificado, la próxima sesión vuelve a la duración y el modo recordados.
        if (saved is not null) ApplySettings();
        RefreshState();
        if (NeedsClock) StartClock();
        if (saved is null) return;
        _summaryTasks = saved.CompletedTasks.Length;
        await Tasks.LoadAsync(saved.GoalId);
        // Ni el resumen ni los logros entran en el manejo de errores del guardado: la sesión ya está guardada.
        if (!await ShowSummaryAsync(saved)) return;
        await LoadCelebrationAsync();
        // Un solo anuncio: si se anunciaron logros nuevos, basta con ellos; dos seguidos se pisarían en el lector.
        var celebrationAnnounced = HasCelebration && _announcedCelebration != announcedBefore;
        if (_isVisible && IsSummaryVisible && !celebrationAnnounced)
            _announcer.Announce(string.Format(CultureInfo.CurrentCulture, AppResources.Session_SummaryAnnouncement,
                StudyStatsService.FormatSpokenDuration(StudyStatsService.ToMinutes(saved.DurationSeconds))));
    }

    /// <summary>
    /// Pasa al estado de resumen con las estadísticas leídas tras guardar. Si su cálculo falla, solo se ven los minutos.
    /// Devuelve falso si mientras tanto empezó otra sesión y el resumen ya no se muestra.
    /// </summary>
    private async Task<bool> ShowSummaryAsync(StudySession saved)
    {
        SessionSummary? summary = null;
        try
        {
            var statsTask = _stats.GetStatsAsync();
            var targetsTask = _db.GetWeeklyGoalsAsync();
            await Task.WhenAll(statsTask, targetsTask);
            var stats = await statsTask;
            summary = StudyStatsService.GetSessionSummary(saved, stats,
                StudyStatsService.GetGlobalWeeklyGoal(await targetsTask, stats), _time.LocalTimeZone);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo calcular el resumen de la sesión; se muestran solo los minutos.");
        }
        // Mientras se leía pudo empezar otra sesión (desde otra pantalla).
        if (_session.HasStarted) return false;

        _summary = summary;
        _summaryGoalId = saved.GoalId;
        _summaryDay = _time.GetLocalNow().Date;
        var minutes = StudyStatsService.ToMinutes(saved.DurationSeconds);
        SummaryMinutes = StudyStatsService.FormatDuration(minutes);
        SummaryMinutesDescription = string.Format(CultureInfo.CurrentCulture, AppResources.Session_SummaryMinutesDescription,
            StudyStatsService.FormatSpokenDuration(minutes));
        // Primero los valores de antes, sin animar; después los de ahora, que el anillo y la racha animan.
        AnimateSummary = false;
        SummaryWeekProgress = summary?.WeeklyGoalBefore?.Progress ?? 0;
        SummaryStreakDays = summary?.StreakDaysBefore ?? 0;
        NotifySummary();
        IsSummaryVisible = true;
        AnimateSummary = true;
        SummaryWeekProgress = summary?.WeeklyGoalAfter?.Progress ?? 0;
        SummaryStreakDays = summary?.StreakDays ?? 0;
        return true;
    }

    private void NotifySummary()
    {
        OnPropertyChanged(nameof(SummaryHasWeeklyGoal));
        OnPropertyChanged(nameof(SummaryShowWeekTotal));
        OnPropertyChanged(nameof(SummaryWeekGoalLabel));
        OnPropertyChanged(nameof(SummaryWeekGoalRemaining));
        OnPropertyChanged(nameof(SummaryWeekGoalDescription));
        OnPropertyChanged(nameof(SummaryWeekTotal));
        OnPropertyChanged(nameof(SummaryHasStreak));
        OnPropertyChanged(nameof(SummaryStreakIncreased));
        OnPropertyChanged(nameof(SummaryHasTasks));
        OnPropertyChanged(nameof(SummaryTasksLabel));
    }

    private void HideSummary()
    {
        if (!IsSummaryVisible) return;
        IsSummaryVisible = false;
        AnimateSummary = false;
        _summary = null;
        NotifySummary();
        // Los logros ya se vieron en este resumen: no se arrastran al de la sesión siguiente.
        DismissCelebration();
    }

    /// <summary>«Otra sesión»: vuelve al cronómetro y empieza otra sesión con el mismo objetivo.</summary>
    private async Task StartAnotherAsync()
    {
        HideSummary();
        await StartAsync();
    }

    private async Task LoadCelebrationAsync()
    {
        if (_celebration?.Generation != _achievements.DataGeneration) _celebration = null;
        NotifyCelebration();
        // Si no se puede mostrar no se reclama: el lote sigue pendiente en la BD hasta un punto seguro.
        if (!CanPresentCelebration) return;
        try
        {
            // El lote reclamado va al buzón, junto al que otra pantalla reclamó y no llegó a mostrar; se recoge
            // después de reclamar (también si falla) y solo si esta página sigue pudiendo mostrarlo.
            try { await _inbox.ClaimAsync(); }
            finally { TakePendingCelebration(); }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo mostrar la celebración de logros.");
        }
    }

    // Con la página oculta, sin saber si hay una sesión en curso o con una en marcha, no se reclama ni se muestra.
    private bool CanPresentCelebration => _isVisible && !IsRestoring && !_restoreFailed && !_session.HasStarted;

    private bool IsRestoring => Volatile.Read(ref _restoresInProgress) > 0;

    /// <summary>
    /// Pasa el lote del buzón al banner. Un banner sin cerrar no bloquea los logros nuevos: se unen al que ya se
    /// mostraba. Si la página se ocultó mientras se reclamaba, el lote (ya consumido en la BD) se queda en el
    /// buzón para la siguiente pantalla con banner, porque este ViewModel puede descartarse.
    /// </summary>
    private void TakePendingCelebration()
    {
        if (!CanPresentCelebration || _inbox.TakePending() is not { } pending) return;
        _celebration = AchievementCelebration.Merge(_celebration, pending, _achievements.DataGeneration);
        NotifyCelebration();
    }

    private void DismissCelebration()
    {
        _celebration = null;
        NotifyCelebration();
    }

    private void NotifyCelebration()
    {
        // Antes que la visibilidad: el aviso aparece ya completo.
        OnPropertyChanged(nameof(CelebrationBadges));
        OnPropertyChanged(nameof(HasCelebration));
        OnPropertyChanged(nameof(CelebrationText));
        OnPropertyChanged(nameof(CelebrationDetail));
        if (_celebration is null) _announcedCelebration = null;
        if (!HasCelebration || !_isVisible) return;
        var announcement = AchievementCelebration.Announcement(_celebration!);
        if (announcement == _announcedCelebration) return;
        _announcedCelebration = announcement;
        _announcer.Announce(announcement);
    }

    // Mantiene al día una pantalla de sesión que sigue abierta en otra pestaña. Los cambios de sala llegan desde segundo
    // plano: se pasan al contexto de la UI capturado al aparecer.
    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleSessionStateChanged();
        else context.Post(static state => ((SessionViewModel)state!).HandleSessionStateChanged(), this);
    }

    private void HandleSessionStateChanged()
    {
        RefreshState();
        if (!NeedsClock) StopClock();
        else if (_clockCts is null) StartClock();
        if (_session.Goal?.Id == _historyGoalId) return;
        _ = LoadHistoryAsync();
        _ = Tasks.LoadAsync(_session.Goal?.Id);
    }

    private void StartClock()
    {
        StopClock();
        _clockCts = new CancellationTokenSource();
        _ = RunClockAsync(_clockCts.Token);
    }

    private void StopClock()
    {
        _clockCts?.Cancel();
        _clockCts?.Dispose();
        _clockCts = null;
    }

    private async Task RunClockAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(ClockInterval, _time);
        try
        {
            // La primera lectura solo fija la fase de partida: al volver a la pantalla no se vibra por un cambio pasado.
            UpdateClock();
            while (await timer.WaitForNextTickAsync(token)) UpdateClock(fromTick: true);
        }
        catch (OperationCanceledException)
        {
            // El reloj se detiene al pausar, finalizar o salir de la pantalla.
        }
    }

    private void RefreshState()
    {
        if (!HasStarted) IsFocusMode = false;
        UpdateScene();
        ToggleFocusCommand.NotifyCanExecuteChanged();
        NotifyScreen();
        // Una sesión empezada o otro objetivo elegido (aquí o en otra pantalla) cierran el resumen.
        if (_session.HasStarted || _session.Goal?.Id != _summaryGoalId) HideSummary();
        NotifyCelebration();
        _canAlertOnTime = _alerts.CanAlertOnTime;
        UpdateClock();
        OnPropertyChanged(nameof(GoalTitle));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasStarted));
        OnPropertyChanged(nameof(IsBlockedByRoom));
        OnPropertyChanged(nameof(PauseButtonText));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsPomodoro));
        OnPropertyChanged(nameof(CanChangeMode));
        OnPropertyChanged(nameof(ShowPlanEditor));
        OnPropertyChanged(nameof(ShowPomodoroProgress));
        OnPropertyChanged(nameof(ShowFreeDuration));
        OnPropertyChanged(nameof(FreeDurationSummary));
        OnPropertyChanged(nameof(FreeDurationDescription));
        OnPropertyChanged(nameof(ShowFreeModeInfo));
        OnPropertyChanged(nameof(CanTakeBreak));
        OnPropertyChanged(nameof(ShowBreakGuide));
        OnPropertyChanged(nameof(TakeBreakText));
        OnPropertyChanged(nameof(ShowTasks));
        OnPropertyChanged(nameof(ShowAdjustTime));
        TakeBreakCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(PlanSummary));
        OnPropertyChanged(nameof(PlanDescription));
        OnPropertyChanged(nameof(StopwatchDescription));
        OnPropertyChanged(nameof(ShowAlertsUnavailable));
        OnPropertyChanged(nameof(ShowOnTimeHint));
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        FinishCommand.NotifyCanExecuteChanged();
        SelectFreeModeCommand.NotifyCanExecuteChanged();
        SelectPomodoroModeCommand.NotifyCanExecuteChanged();
        EditPomodoroPlanCommand.NotifyCanExecuteChanged();
        EditFreeDurationCommand.NotifyCanExecuteChanged();
        AnotherSessionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasGoalProgress));
    }

    // Se llama cada 500 ms: solo SetProperty, que no notifica si el texto no cambia.
    private void UpdateClock(bool fromTick = false)
    {
        var wasForgotten = Forgotten.IsVisible;
        Forgotten.Refresh();
        if (Forgotten.IsVisible != wasForgotten) OnPropertyChanged(nameof(ShowAdjustTime));
        // Una sola lectura del cronómetro para que la cuenta atrás, la fase y los minutos cuadren entre sí.
        var elapsed = _session.Elapsed;
        var position = IsPomodoro ? _session.Pomodoro.GetPosition(elapsed) : (PomodoroPosition?)null;
        // En Pomodoro solo cuentan los bloques de estudio (lo mismo que StudySessionService.Studied).
        var studied = position?.Studied ?? elapsed;

        // Con duración, el tiempo que queda; negativo al pasarse.
        var remaining = _session.FreeDuration - elapsed;
        UpdateTimeUp(HasStarted && remaining <= TimeSpan.Zero, fromTick);

        Elapsed = position is { } p ? FormatCountdown(p.Remaining)
            : remaining is { } left ? (left > TimeSpan.Zero ? FormatCountdown(left) : "+" + FormatShort(-left))
            : FormatElapsed(elapsed);
        StatusLabel = IsBlockedByRoom ? BlockedByRoomMessage
            : !HasStarted ? AppResources.Session_NotStarted
            : _session.BreakRemaining is not null ? AppResources.Session_Break
            : !IsRunning ? AppResources.Session_Paused
            : position is { } running ? PhaseName(running.Phase)
            : IsTimeUp ? AppResources.Session_TimeUp
            : AppResources.Session_Running;
        UpdatePomodoroProgress(position, fromTick);
        UpdateBreakGuide(fromTick);

        var estimated = _session.Goal?.EstimatedMinutes ?? 0;
        var studiedSeconds = _historySeconds + (int)studied.TotalSeconds;
        GoalProgress = estimated <= 0 ? 0 : Math.Min(1, studiedSeconds / (estimated * 60d));
        GoalMinutes = _session.Goal is null ? string.Empty : string.Format(CultureInfo.CurrentCulture, AppResources.Session_GoalMinutes, StudyStatsService.ToMinutes(studiedSeconds), estimated);
    }

    private void UpdateTimeUp(bool isTimeUp, bool fromTick)
    {
        if (isTimeUp == IsTimeUp) return;
        IsTimeUp = isTimeUp;
        // Como en los descansos: solo el reloj, con la pantalla visible, avisa del cambio. El tono es de SessionSoundService.
        if (!isTimeUp || !fromTick || !_isVisible) return;
        _haptics.Perform(HapticKind.LongPress);
        _announcer.Announce(AppResources.Session_TimeUpAnnouncement);
    }

    private void UpdatePomodoroProgress(PomodoroPosition? position, bool fromTick)
    {
        IsBreak = HasStarted && (position is { Phase: PomodoroPhase.Descanso } || _session.BreakRemaining is not null);
        if (position is not { } p || !HasStarted)
        {
            _lastPhase = null;
            BlockLabel = string.Empty;
            CompletedBlocksLabel = string.Empty;
            return;
        }
        BlockLabel = string.Format(CultureInfo.CurrentCulture, AppResources.Session_BlockLabel, p.Block, PhaseName(p.Phase));
        CompletedBlocksLabel = p.CompletedBlocks == 1
            ? AppResources.Session_CompletedBlocksOne
            : string.Format(CultureInfo.CurrentCulture, AppResources.Session_CompletedBlocksOther, p.CompletedBlocks);
        var phase = (p.Block, p.Phase);
        // Solo el reloj, con la pantalla visible, avisa del cambio: el resto de refrescos solo actualizan la referencia.
        if (fromTick && _isVisible && IsRunning && _lastPhase is { } last && last != phase) _haptics.Perform(HapticKind.LongPress);
        _lastPhase = phase;
    }

    private void UpdateBreakGuide(bool fromTick)
    {
        var remaining = _session.BreakRemaining;
        var guide = remaining is { } left ? (left > TimeSpan.Zero ? BreakGuide.Resting : BreakGuide.Over)
            : _session.ShouldSuggestBreak ? BreakGuide.Suggested
            : BreakGuide.None;
        BreakMessage = guide switch
        {
            BreakGuide.Suggested => string.Format(CultureInfo.CurrentCulture, AppResources.Session_BreakSuggestion,
                StudyStatsService.FormatDuration((int)_session.Uninterrupted.TotalMinutes)),
            BreakGuide.Resting => string.Format(CultureInfo.CurrentCulture, AppResources.Session_BreakRemaining, FormatCountdown(remaining!.Value)),
            BreakGuide.Over => AppResources.Session_BreakOver,
            _ => string.Empty
        };
        if (guide == _breakGuide) return;
        _breakGuide = guide;
        // Como en Pomodoro: solo el reloj, con la pantalla visible, avisa del cambio.
        if (!fromTick || !_isVisible || guide is not (BreakGuide.Suggested or BreakGuide.Over)) return;
        _haptics.Perform(HapticKind.LongPress);
        _announcer.Announce(BreakMessage);
    }

    private static string PhaseName(PomodoroPhase phase) => phase == PomodoroPhase.Descanso ? AppResources.Session_Break : AppResources.Session_Study;

    private static string FormatElapsed(TimeSpan elapsed) =>
        $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    // Se redondea hacia arriba: al empezar se ve «25:00» y la fase cambia justo al llegar a «00:00».
    private static string FormatCountdown(TimeSpan remaining) => FormatShort(TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds)));

    private static string FormatShort(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes:00}:{time.Seconds:00}";

    private async Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la sesión de estudio.");
        await _dialogs.ShowAlertAsync(AppResources.StudyPlan_ErrorTitle, AppResources.StudyPlan_UnexpectedError);
    }
}
