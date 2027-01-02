using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>MainPage</c> (Hoy): saludo, Hero semanal con anillo (meta semanal global o, sin ella, los minutos de
/// hoy), sesión en curso, objetivos sugeridos, «Amigos ahora» (sala propia en curso) y, para el panel de escritorio, la
/// semana en minibarras y el resumen de recordatorios. En Windows, <see cref="WeekPlan"/> sustituye a los objetivos
/// sugeridos y a las minibarras. Sin objetivos muestra el estado vacío.
/// </summary>
public sealed class MainViewModel : BaseViewModel
{
    private static readonly TimeSpan ClockInterval = TimeSpan.FromSeconds(1);
    /// <summary>Cada cuánto se recalcula la fase de «Amigos ahora» con el reloj, sin red.</summary>
    private static readonly TimeSpan FriendsPhaseInterval = TimeSpan.FromSeconds(15);
    /// <summary>Cada cuánto se comprueba en Windows si ha cambiado el día con Hoy abierta.</summary>
    internal static readonly TimeSpan DayCheckInterval = TimeSpan.FromMinutes(1);
    /// <summary>Objetivos de «Para estudiar hoy» (escritorio); en móvil se ve solo el primero («Siguiente objetivo»).</summary>
    internal const int TodayGoalCount = 3;
    /// <summary>Avatares del montón de «Amigos ahora»; a partir del cuarto, una ficha «+N».</summary>
    internal const int MaxStackedAvatars = 3;
    /// <summary>Alto máximo de una minibarra de «Tu semana».</summary>
    internal const double MaxMiniBarHeight = 56;
    internal const double MinMiniBarHeight = 4;

    private readonly StudySessionService _session;
    private readonly StudyStatsService _stats;
    private readonly DBManager _db;
    private readonly INavigationService _navigation;
    private readonly TimeProvider _time;
    private readonly ILogger<MainViewModel> _logger;
    private readonly IAchievementService _achievements;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly CelebrationInbox _inbox;
    private readonly IKeyboardShortcutService _shortcuts;
    private readonly IHapticService _haptics;
    private readonly StudyReminderService? _reminders;
    private readonly IActiveRoomGate? _roomGate;
    private readonly Lazy<IRoomsService>? _rooms;
    private CelebrationBatch? _celebration;
    // Último texto anunciado al lector de pantalla: el banner solo se anuncia al aparecer o al cambiar su contenido.
    private string? _announcedCelebration;
    private bool _sessionRestored;
    private CancellationTokenSource? _clockCts;
    private CancellationTokenSource? _friendsClockCts;
    private SynchronizationContext? _uiContext;
    private bool _isVisible;
    private readonly WelcomeService? _welcome;
    private bool _welcomeChecked;
    // Servicio de salas al que está suscrito Hoy (solo si ya existía o hay una sala activa).
    private IRoomsService? _subscribedRooms;
    private bool _hasGoals = true;
    private int _todaySeconds;
    private int _weekSeconds;
    private int _streakDays;
    private IReadOnlyList<TodayGoalItem> _todayGoals = [];
    private string _activeSessionTopic = string.Empty;
    private int _activeGoalStudiedSeconds;
    private string _activeSessionElapsed = "00:00:00";
    private string _activeSessionMinutes = string.Empty;
    private WeeklyGoalProgress? _weeklyGoal;
    private IReadOnlyList<WeekDayProgress> _weekBars = [];
    private string _weekBarsDescription = string.Empty;
    private string _remindersSummary = AppResources.Profile_RemindersNone;
    private string _remindersDescription = AppResources.Profile_RemindersNoneDescription;
    private FriendsNowState? _friendsNow;
    private bool _animateHeroChanges;
    // Hay una carga correcta anterior con la que comparar los minutos de la semana.
    private bool _dashboardLoaded;
    private CancellationTokenSource? _dayCts;
    private DateTime _shownDay;
    private bool _sessionWasStarted;
    private bool _reloadPending;

    /// <summary>Meta semanal global; las de tema se ven en Progreso.</summary>
    public WeeklyGoalProgress? WeeklyGoal
    {
        get => _weeklyGoal;
        private set { if (SetProperty(ref _weeklyGoal, value)) NotifyHero(); }
    }
    public bool HasWeeklyGoal => WeeklyGoal is not null;
    /// <summary>Sin meta semanal, el Hero invita a fijarla en Plan.</summary>
    public bool ShowSetWeeklyGoal => WeeklyGoal is null;

    /// <summary>«Viernes, 16 de octubre».</summary>
    public string TodayLabel
    {
        get
        {
            var culture = CultureInfo.CurrentCulture;
            var text = _time.GetLocalNow().ToString(AppResources.Common_DateWeekdayFormat, culture);
            return char.ToUpper(text[0], culture) + text[1..];
        }
    }
    public string Greeting => _time.GetLocalNow().Hour switch
    {
        >= 6 and < 14 => AppResources.Main_GreetingMorning,
        >= 14 and < 21 => AppResources.Main_GreetingAfternoon,
        _ => AppResources.Main_GreetingEvening
    };
    public int StreakDays
    {
        get => _streakDays;
        private set { if (SetProperty(ref _streakDays, value)) OnPropertyChanged(nameof(StreakChipLabel)); }
    }
    public override bool IsEmpty => !_hasGoals;

    // --- Hero semanal ---

    /// <summary>Con meta, lo estudiado de la semana frente a ella; sin meta, el anillo va vacío (no hay meta diaria).</summary>
    public double HeroRingProgress => WeeklyGoal?.Progress ?? 0;
    /// <summary>Porcentaje de la meta semanal: la cifra del anillo con meta, que sube contando.</summary>
    public int HeroRingPercent => WeeklyGoal is { } goal ? (int)Math.Floor(goal.Progress * 100) : 0;
    /// <summary>Minutos de hoy: la cifra del anillo sin meta, que sube contando.</summary>
    public int TodayMinutesValue => StudyStatsService.ToMinutes(_todaySeconds);
    /// <summary>
    /// True solo durante la recarga en la que suben los minutos de la semana (una sesión nueva): entonces el anillo, la
    /// cifra y la racha se celebran. Vuelve a false al empezar la siguiente carga, así que el primer arranque o bajar la
    /// meta semanal (que sube el porcentaje) no celebran.
    /// </summary>
    public bool AnimateHeroChanges { get => _animateHeroChanges; private set => SetProperty(ref _animateHeroChanges, value); }
    public string HeroRingCaption => HasWeeklyGoal ? AppResources.Main_RingCaptionGoal : AppResources.Main_RingCaptionToday;
    /// <summary>
    /// «3 h de 5 h» con meta; sin ella, el total de la semana («3 h 20 min»). Cada duración va sin cortes: solo puede
    /// saltar de línea alrededor de «de».
    /// </summary>
    public string HeroTitle => WeeklyGoal is { } goal
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Main_HeroGoalProgress,
            StudyStatsService.FormatDurationUnbroken(goal.StudiedMinutes), StudyStatsService.FormatDurationUnbroken(goal.TargetMinutes))
        : StudyStatsService.FormatDurationUnbroken(StudyStatsService.ToMinutes(_weekSeconds));
    /// <summary>«Te faltan 2 h para tu meta semanal», la meta cumplida o, sin meta, la invitación a fijarla en Plan.</summary>
    public string HeroLine => WeeklyGoal switch
    {
        null => AppResources.Main_HeroNoGoal,
        { IsMet: true } => AppResources.Main_HeroGoalMet,
        var goal => string.Format(CultureInfo.CurrentCulture,
            StudyStatsService.IsSingularDuration(goal.RemainingMinutes) ? AppResources.Main_HeroRemaining_One : AppResources.Main_HeroRemaining_Other,
            StudyStatsService.FormatDuration(goal.RemainingMinutes))
    };
    /// <summary>Descripción accesible del anillo, sin abreviaturas.</summary>
    public string HeroRingDescription => WeeklyGoal?.Description
        ?? string.Format(CultureInfo.CurrentCulture, AppResources.Main_HeroTodayDescription,
            StudyStatsService.FormatSpokenDuration(StudyStatsService.ToMinutes(_todaySeconds)));
    /// <summary>«54 min hoy»: con meta va en un chip; sin meta ya está en el anillo.</summary>
    public string TodayChipLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Main_TodayChip,
        StudyStatsService.FormatDuration(StudyStatsService.ToMinutes(_todaySeconds)));
    public string StreakChipLabel => string.Format(CultureInfo.CurrentCulture,
        StreakDays == 1 ? AppResources.Main_StreakChip_One : AppResources.Main_StreakChip_Other, StreakDays);

    // --- Sesión en curso ---

    public bool HasActiveSession => _session.HasStarted && _session.Goal is not null;
    public string ActiveSessionTitle => _session.Goal?.Title ?? string.Empty;
    public string ActiveSessionStatus => Forgotten.IsVisible ? AppResources.Forgotten_Question
        : _session.IsRunning ? AppResources.Main_SessionRunning : AppResources.Main_SessionPaused;
    /// <summary>«¿Se te olvidó parar?», en la tarjeta de la sesión en curso.</summary>
    public ForgottenSessionModel Forgotten { get; }
    public string ActiveSessionTopic { get => _activeSessionTopic; private set => SetProperty(ref _activeSessionTopic, value); }
    public string ActiveSessionElapsed { get => _activeSessionElapsed; private set => SetProperty(ref _activeSessionElapsed, value); }
    /// <summary>«56 / 90 min»: lo estudiado del objetivo, contando la sesión en curso.</summary>
    public string ActiveSessionMinutes { get => _activeSessionMinutes; private set => SetProperty(ref _activeSessionMinutes, value); }

    // --- Objetivos sugeridos ---

    /// <summary>Hasta 3 objetivos activos en el orden de <see cref="SuggestTodayGoals"/>.</summary>
    public IReadOnlyList<TodayGoalItem> TodayGoals
    {
        get => _todayGoals;
        private set
        {
            if (!SetProperty(ref _todayGoals, value)) return;
            OnPropertyChanged(nameof(NextGoal));
            OnPropertyChanged(nameof(HasNextGoal));
            OnPropertyChanged(nameof(NextGoalTopic));
        }
    }
    /// <summary>El primero de <see cref="TodayGoals"/> («Siguiente objetivo» en móvil).</summary>
    public StudyGoal? NextGoal => TodayGoals.Count > 0 ? TodayGoals[0].Goal : null;
    public bool HasNextGoal => TodayGoals.Count > 0;
    public string NextGoalTopic => TodayGoals.Count > 0 ? TodayGoals[0].Topic : string.Empty;

    // --- Amigos ahora (sala propia en curso) ---

    public bool HasFriendsNow => _friendsNow is not null;
    /// <summary>Hasta 3 avatares de las otras personas de la sala; sin nadie más, el propio.</summary>
    public IReadOnlyList<FriendAvatarItem> FriendsNowAvatars => _friendsNow?.Avatars ?? [];
    /// <summary>«+2» si hay más personas de las que caben en el montón.</summary>
    public string FriendsNowOverflow => _friendsNow is { Overflow: > 0 } state
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Main_FriendsNowOverflow, state.Overflow)
        : string.Empty;
    public bool HasFriendsNowOverflow => _friendsNow is { Overflow: > 0 };
    /// <summary>«En tu sala: Lucía y 3 más» (la lista de participantes puede venir de la caché: no se afirma «ahora»).</summary>
    public string FriendsNowText => _friendsNow?.Text ?? string.Empty;
    /// <summary>Bloque de la sala: «Estudio · bloque 2 de 4», «Descanso», «En espera»…</summary>
    public string FriendsNowPhase => _friendsNow?.Phase ?? string.Empty;

    // --- Panel de escritorio: semana y recordatorios ---

    /// <summary>Lunes a domingo de esta semana, con barras de hasta <see cref="MaxMiniBarHeight"/>.</summary>
    public IReadOnlyList<WeekDayProgress> WeekBars { get => _weekBars; private set => SetProperty(ref _weekBars, value); }
    /// <summary>«3 h 20 min esta semana».</summary>
    public string WeekTotalLabel => string.Format(CultureInfo.CurrentCulture, AppResources.Main_WeekTotal,
        StudyStatsService.FormatDuration(StudyStatsService.ToMinutes(_weekSeconds)));
    public string WeekBarsDescription { get => _weekBarsDescription; private set => SetProperty(ref _weekBarsDescription, value); }
    /// <summary>Solo donde los avisos llegan (Android e iOS): en Windows la tarjeta no se muestra.</summary>
    public bool HasReminders => _reminders is { IsSupported: true };
    public string RemindersSummary { get => _remindersSummary; private set => SetProperty(ref _remindersSummary, value); }
    public string RemindersDescription { get => _remindersDescription; private set => SetProperty(ref _remindersDescription, value); }

    /// <summary>Semana planificada y siguiente paso. Nulo donde no se usa (todo menos Windows): Hoy no la consulta ni la dibuja.</summary>
    public WeekPlanModel? WeekPlan { get; }

    // --- Comandos ---

    /// <summary>Abre Plan con el formulario de nuevo objetivo desplegado (también Ctrl+N).</summary>
    public AsyncRelayCommand OpenPlanCommand { get; }
    /// <summary>Abre Plan, donde se fija la meta semanal (Hero sin meta).</summary>
    public AsyncRelayCommand OpenWeeklyGoalCommand { get; }
    public AsyncRelayCommand ContinueSessionCommand { get; }
    public AsyncRelayCommand StudyNextGoalCommand { get; }
    /// <summary>«Estudiar» de una fila de «Para estudiar hoy».</summary>
    public AsyncRelayCommand<TodayGoalItem> StudyGoalCommand { get; }
    /// <summary>«Volver a la sala» de «Amigos ahora».</summary>
    public AsyncRelayCommand OpenRoomCommand { get; }
    public AsyncRelayCommand OpenRemindersCommand { get; }
    /// <summary>Abre Tú desde «Ver mis logros» del aviso de celebración.</summary>
    public AsyncRelayCommand OpenProfileCommand { get; }
    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }
    public RelayCommand DismissCelebrationCommand { get; }
    public bool HasCelebration => _celebration is { Count: > 0 } batch
        && batch.Generation == _achievements.DataGeneration && _sessionRestored && !_session.HasStarted;
    /// <summary>Símbolos de los logros del aviso (como mucho tres).</summary>
    public IReadOnlyList<CelebrationBadge> CelebrationBadges => HasCelebration ? AchievementCelebration.Badges(_celebration!) : [];
    public string CelebrationText => HasCelebration ? AchievementCelebration.Title(_celebration!) : string.Empty;
    /// <summary>Nombres de los logros del lote; con muchos, los primeros y una remisión al perfil.</summary>
    public string CelebrationDetail => HasCelebration ? AchievementCelebration.Detail(_celebration!) : string.Empty;

    /// <param name="reminders">Resumen de recordatorios del panel de escritorio; sin él no se muestra.</param>
    /// <param name="roomGate">Dice, sin crear el servicio de salas, si hay una sala activa.</param>
    /// <param name="rooms">
    /// Servicio de salas perezoso: no se crea en el arranque (ni <c>Conexion</c>) salvo que haya una sala activa. Sin él
    /// no se muestra «Amigos ahora».
    /// </param>
    /// <param name="weekPlanSettings">Si se ve el mes o la semana; sin él, el mes.</param>
    /// <param name="weekPlan">Semana planificada; solo se usa si la plataforma la admite (<see cref="WeekPlanService.IsSupported"/>).</param>
    public MainViewModel(StudySessionService session, StudyStatsService stats, DBManager db,
        INavigationService navigation, TimeProvider time, ILogger<MainViewModel> logger, IAchievementService achievements,
        IAccessibilityAnnouncer announcer, CelebrationInbox inbox, IKeyboardShortcutService shortcuts,
        IHapticService haptics, UserAvatarModel? currentUser = null, StudyReminderService? reminders = null, IActiveRoomGate? roomGate = null,
        Lazy<IRoomsService>? rooms = null, WelcomeService? welcome = null,
        WeekPlanService? weekPlan = null, IDialogService? dialogs = null, WeekPlanSettingsService? weekPlanSettings = null)
    {
        if (weekPlan is { IsSupported: true } && dialogs is not null)
            WeekPlan = new WeekPlanModel(weekPlan, session, dialogs, logger, OpenSessionAsync, weekPlanSettings);
        CurrentUser = currentUser;
        _announcer = announcer;
        _inbox = inbox;
        _shortcuts = shortcuts;
        _haptics = haptics;
        _session = session;
        _stats = stats;
        _db = db;
        _navigation = navigation;
        _time = time;
        _logger = logger;
        _achievements = achievements;
        _reminders = reminders;
        _roomGate = roomGate;
        _rooms = rooms;
        _welcome = welcome;
        OpenProfileCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(ProfileViewModel.Route), OnNavigationErrorAsync);
        DismissCelebrationCommand = new RelayCommand(DismissCelebration);
        OpenPlanCommand = new AsyncRelayCommand(
            () => _navigation.GoToAsync(AppRoutes.Plan, new Dictionary<string, object> { [StudyPlanViewModel.NewGoalParameter] = true }),
            OnNavigationErrorAsync);
        OpenWeeklyGoalCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(AppRoutes.Plan), OnNavigationErrorAsync);
        ContinueSessionCommand = new AsyncRelayCommand(() => OpenSessionAsync(_session.Goal), OnNavigationErrorAsync, () => HasActiveSession);
        StudyNextGoalCommand = new AsyncRelayCommand(() => OpenSessionAsync(NextGoal), OnNavigationErrorAsync, () => HasNextGoal);
        StudyGoalCommand = new AsyncRelayCommand<TodayGoalItem>(item => OpenSessionAsync(item?.Goal), OnNavigationErrorAsync);
        OpenRoomCommand = new AsyncRelayCommand(OpenRoomAsync, OnNavigationErrorAsync, () => HasFriendsNow);
        OpenRemindersCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(RemindersViewModel.Route), OnNavigationErrorAsync);
        Forgotten = new ForgottenSessionModel(session, dialogs, navigation, time, OnForgottenErrorAsync);

        async Task OnForgottenErrorAsync(Exception ex)
        {
            _logger.LogError(ex, "No se pudo resolver la sesión olvidada.");
            if (dialogs is not null) await dialogs.ShowAlertAsync(AppResources.StudyPlan_ErrorTitle, AppResources.StudyPlan_UnexpectedError);
        }
    }

    public async Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        // La celebración de la carga anterior ya se aplicó: esta decide la suya.
        AnimateHeroChanges = false;
        // Ctrl+N abre Plan con el formulario de nuevo objetivo mientras Hoy está visible.
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _shortcuts.ShortcutInvoked += OnShortcutInvoked;
        // _sessionRestored conserva el valor de la carga anterior hasta que termine esta: un banner sin cerrar
        // no desaparece y reaparece al volver a Hoy. En la primera carga vale false y no se muestra ni se reclama.
        OnPropertyChanged(nameof(TodayLabel));
        OnPropertyChanged(nameof(Greeting));
        _sessionRestored = await RestoreActiveSessionAsync();
        if (!_isVisible) return;
        if (!_welcomeChecked && _welcome is not null && _sessionRestored && !_session.HasStarted)
        {
            _welcomeChecked = true;
            try
            {
                var show = await _welcome.ShouldShowAsync();
                if (!_isVisible) return;
                if (show && !_navigation.CanGoBack && !_navigation.IsOpen(WelcomeViewModel.Route))
                {
                    await _navigation.GoToAsync(WelcomeViewModel.Route);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudo mostrar la bienvenida. Se continúa con Hoy.");
            }
        }
        NotifyCelebration();
        await LoadDashboardAsync();
        if (WeekPlan is not null) await OfferPastBlocksAsync();
        // También si no se pudo recuperar la sesión: los logros pendientes se evalúan igualmente.
        await LoadCelebrationAsync();
        if (!_isVisible) return;
        // En Windows OnAppearing no siempre se repite al volver a la pestaña: se escucha al servicio mientras
        // Hoy está visible para que la tarjeta siga a una pausa o reanudación hecha desde otra pantalla.
        _session.StateChanged -= OnSessionStateChanged;
        _session.StateChanged += OnSessionStateChanged;
        SubscribeRooms();
        RefreshFriendsNow();
        if (_session.IsRunning) StartClock();
        if (WeekPlan is not null) StartDayWatch();
    }

    /// <summary>Detiene el reloj en vivo y deja de escuchar la sesión y la sala mientras Hoy no está visible.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _session.StateChanged -= OnSessionStateChanged;
        UnsubscribeRooms();
        StopClock();
        StopFriendsClock();
        StopDayWatch();
    }

    private void OnShortcutInvoked(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut != KeyboardShortcut.NewGoal || !OpenPlanCommand.CanExecute(null)) return;
        e.Handled = true;
        OpenPlanCommand.Execute(null);
    }

    /// <summary>
    /// Puede llegar desde un hilo de fondo (<see cref="StudySessionService.NotifyRoomStateChanged"/> lo lanza el servicio de
    /// salas): se pasa al contexto de la UI capturado al aparecer.
    /// </summary>
    private void OnSessionStateChanged(object? sender, EventArgs e) =>
        RunOnUi(static vm => vm.HandleSessionStateChanged());

    private void HandleSessionStateChanged()
    {
        if (!_isVisible) return;
        NotifyActiveSession();
        RefreshActiveSessionClock();
        // Unirse a una sala desde otra pantalla también llega por aquí: entonces ya hay servicio al que escuchar.
        SubscribeRooms();
        RefreshFriendsNow();
        if (!_session.IsRunning) StopClock();
        else if (_clockCts is null) StartClock();
        // Al empezar, terminar o descartar una sesión cambian los objetivos sugeridos y la semana; al pausarla, solo la tarjeta.
        if (_session.HasStarted != _sessionWasStarted) _ = LoadDashboardAsync();
        else if (WeekPlan is not null) _ = WeekPlan.RefreshNextStepAsync();
    }

    private void OnRoomsStateChanged(object? sender, EventArgs e) =>
        RunOnUi(static vm => { if (vm._isVisible) vm.RefreshFriendsNow(); });

    private void RunOnUi(Action<MainViewModel> action)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) action(this);
        else context.Post(state => action((MainViewModel)state!), this);
    }

    private void NotifyActiveSession()
    {
        OnPropertyChanged(nameof(HasActiveSession));
        OnPropertyChanged(nameof(ActiveSessionTitle));
        OnPropertyChanged(nameof(ActiveSessionStatus));
        ContinueSessionCommand.NotifyCanExecuteChanged();
        NotifyCelebration();
    }

    // Hoy es la primera pestaña: aquí se recupera la sesión que estaba en curso al cerrarse la app.
    private async Task<bool> RestoreActiveSessionAsync()
    {
        var restored = true;
        try
        {
            await _session.RestoreAsync();
        }
        catch (Exception ex)
        {
            restored = false;
            _logger.LogError(ex, "No se pudo recuperar la sesión en curso.");
        }
        NotifyActiveSession();
        return restored;
    }

    private async Task LoadCelebrationAsync()
    {
        if (_celebration?.Generation != _achievements.DataGeneration) _celebration = null;
        NotifyCelebration();
        try
        {
            // Recupera las evaluaciones que quedaron pendientes (p. ej. tras un fallo al finalizar una sesión).
            await _achievements.EvaluateAsync();
            // Si no se puede mostrar no se reclama: el lote sigue pendiente en la BD.
            if (!CanPresentCelebration) return;
            // El lote reclamado va al buzón, junto al que otra pantalla reclamó y no llegó a mostrar; se recoge
            // después de reclamar (también si falla) y solo si Hoy sigue pudiendo mostrarlo.
            try { await _inbox.ClaimAsync(); }
            finally { TakePendingCelebration(); }
        }
        catch (Exception ex)
        {
            // El resumen y la sesión siguen disponibles aunque la evaluación de logros falle: no es un error de guardado.
            _logger.LogWarning(ex, "No se pudieron actualizar los logros en Hoy.");
        }
    }

    // Sin saber si hay una sesión en curso, con una en marcha o con Hoy oculto, no se reclama ni se muestra.
    private bool CanPresentCelebration => _isVisible && _sessionRestored && !_session.HasStarted;

    /// <summary>
    /// Pasa el lote del buzón al banner. Un banner sin cerrar no bloquea los logros nuevos: se unen al que ya se
    /// mostraba. Si Hoy ya no puede mostrarlo, el lote se queda en el buzón para la siguiente pantalla.
    /// </summary>
    private void TakePendingCelebration()
    {
        if (!CanPresentCelebration || _inbox.TakePending() is not { } pending) return;
        // Solo los logros nuevos vibran: la sesión ya vibra al guardarse.
        if (pending.Count > 0) _haptics.Perform(HapticKind.Click);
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

    private async Task LoadDashboardAsync()
    {
        if (IsBusy)
        {
            // Con la semana planificada, o si la sesión empezó o terminó, un cambio que llega durante la carga la repite al terminar.
            _reloadPending |= WeekPlan is not null || _session.HasStarted != _sessionWasStarted;
            return;
        }
        IsBusy = true;
        ErrorMessage = null;
        _shownDay = _time.GetLocalNow().Date;
        _sessionWasStarted = _session.HasStarted;
        try
        {
            var statsTask = _stats.GetStatsAsync();
            var goalsTask = _db.GetGoalsAsync();
            var topicsTask = _db.GetTopicsAsync();
            var studiedTask = _db.GetStudiedSecondsByGoalAsync();
            // Solo la tabla de metas: el progreso de la global sale de las estadísticas de la semana.
            var weeklyGoalsTask = _db.GetWeeklyGoalsAsync();
            var remindersTask = LoadRemindersSummaryAsync();
            var planTask = WeekPlan?.LoadAsync();
            var generation = _db.DataGeneration;
            await Task.WhenAll(statsTask, goalsTask, topicsTask, studiedTask, weeklyGoalsTask, remindersTask, planTask ?? Task.CompletedTask);

            var stats = await statsTask;
            // Solo una sesión nueva (suben los minutos de la semana) celebra el anillo, la cifra y la racha. Se fija antes
            // de cambiar los valores para que la vista lo vea al recibirlos.
            AnimateHeroChanges = _dashboardLoaded && stats.WeekSeconds > _weekSeconds;
            _todaySeconds = stats.TodaySeconds;
            _weekSeconds = stats.WeekSeconds;
            StreakDays = stats.StreakDays;
            WeeklyGoal = StudyStatsService.GetGlobalWeeklyGoal(await weeklyGoalsTask, stats);
            NotifyHero();
            if (WeekPlan is null) LoadWeekBars(stats);

            var goals = await goalsTask;
            var studied = await studiedTask;
            var topics = (await topicsTask).ToDictionary(t => t.Id, t => t.Name);
            foreach (var goal in goals) goal.StudiedSeconds = studied.GetValueOrDefault(goal.Id);
            _hasGoals = goals.Count > 0;
            NotifyEmptyChanged();

            TodayGoals = SuggestTodayGoals(goals, _session.HasStarted ? _session.Goal?.Id : null, TodayGoalCount)
                .Select(g => new TodayGoalItem(g, topics.GetValueOrDefault(g.TopicId, string.Empty)))
                .ToList();
            StudyNextGoalCommand.NotifyCanExecuteChanged();

            var activeGoalId = _session.Goal?.Id;
            _activeGoalStudiedSeconds = activeGoalId is null ? 0 : studied.GetValueOrDefault(activeGoalId);
            ActiveSessionTopic = _session.Goal is { } active ? topics.GetValueOrDefault(active.TopicId, string.Empty) : string.Empty;
            RefreshActiveSessionClock();
            if (WeekPlan is not null && planTask is not null)
                await WeekPlan.ShowAsync(await planTask, goals, topics, TodayGoals, generation);
            _dashboardLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo cargar el resumen de Hoy.");
            ErrorMessage = AppResources.Main_LoadError;
        }
        finally
        {
            IsBusy = false;
        }
        if (!_reloadPending) return;
        _reloadPending = false;
        if (_isVisible) await LoadDashboardAsync();
    }

    // Con una sesión en marcha se espera: podría ser la de uno de esos bloques, empezada antes de medianoche.
    private Task OfferPastBlocksAsync() =>
        WeekPlan is not null && CanPresentCelebration ? WeekPlan.OfferPastAsync() : Task.CompletedTask;

    private void StartDayWatch()
    {
        StopDayWatch();
        _dayCts = new CancellationTokenSource();
        _ = WatchDayAsync(_dayCts.Token);
    }

    private void StopDayWatch()
    {
        _dayCts?.Cancel();
        _dayCts?.Dispose();
        _dayCts = null;
    }

    // Se compara la fecha cada minuto en vez de esperar a medianoche: también vale tras suspender el equipo o cambiar la hora.
    private async Task WatchDayAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(DayCheckInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (_time.GetLocalNow().Date == _shownDay) continue;
                OnPropertyChanged(nameof(TodayLabel));
                await LoadDashboardAsync();
                await OfferPastBlocksAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Hoy ya no está visible.
        }
    }

    private void NotifyHero()
    {
        OnPropertyChanged(nameof(HasWeeklyGoal));
        OnPropertyChanged(nameof(ShowSetWeeklyGoal));
        OnPropertyChanged(nameof(HeroRingProgress));
        OnPropertyChanged(nameof(HeroRingPercent));
        OnPropertyChanged(nameof(TodayMinutesValue));
        OnPropertyChanged(nameof(HeroRingCaption));
        OnPropertyChanged(nameof(HeroTitle));
        OnPropertyChanged(nameof(HeroLine));
        OnPropertyChanged(nameof(HeroRingDescription));
        OnPropertyChanged(nameof(TodayChipLabel));
        OnPropertyChanged(nameof(WeekTotalLabel));
    }

    /// <summary>Minibarras de «Tu semana», escaladas al día con más estudio, con la misma lógica que Progreso.</summary>
    private void LoadWeekBars(StudyStats stats)
    {
        var minutes = stats.Week.Select(d => (d.Date, Minutes: StudyStatsService.ToMinutes(d.Seconds))).ToList();
        var max = minutes.Count == 0 ? 0 : minutes.Max(d => d.Minutes);
        WeekBars = minutes
            .Select(d => new WeekDayProgress(d.Date, d.Minutes,
                d.Minutes == 0 ? MinMiniBarHeight : Math.Max(MinMiniBarHeight * 2, MaxMiniBarHeight * d.Minutes / max), stats.Today))
            .ToList();
        var culture = CultureInfo.CurrentCulture;
        WeekBarsDescription = string.Format(culture, AppResources.Main_WeekBarsDescription, string.Join(", ", WeekBars.Select(d =>
            string.Format(culture, d.IsFuture ? AppResources.Progress_ChartDayNoData : AppResources.Progress_ChartDayMinutes,
                culture.DateTimeFormat.GetDayName(d.Date.DayOfWeek), d.Minutes))));
    }

    /// <summary>El mismo resumen que la fila Recordatorios de Tú (<see cref="ProfileViewModel.DescribeReminders"/>).</summary>
    private async Task LoadRemindersSummaryAsync()
    {
        if (_reminders is not { IsSupported: true }) return;
        try
        {
            var reminders = await _reminders.GetRemindersAsync();
            (RemindersSummary, RemindersDescription) = ProfileViewModel.DescribeReminders(reminders, _reminders.GetLocalNow());
        }
        catch (Exception ex)
        {
            // El resumen es secundario: si falla, la tarjeta invita a abrir la pantalla sin marcar error en Hoy.
            _logger.LogWarning(ex, "No se pudo leer el resumen de recordatorios en Hoy.");
            RemindersSummary = AppResources.Profile_RemindersTapToSee;
            RemindersDescription = AppResources.Reminders_Title;
        }
    }

    /// <summary>
    /// Objetivo activo que conviene estudiar ahora: primero los empezados, después por prioridad y, a igualdad,
    /// el que menos falta por completar. Se excluye el de la sesión en curso, que ya tiene su tarjeta.
    /// </summary>
    internal static StudyGoal? SuggestNextGoal(IEnumerable<StudyGoal> goals, string? excludedGoalId) =>
        SuggestTodayGoals(goals, excludedGoalId, 1).FirstOrDefault();

    /// <summary>Los <paramref name="count"/> primeros objetivos en el orden de <see cref="SuggestNextGoal"/>.</summary>
    internal static IReadOnlyList<StudyGoal> SuggestTodayGoals(IEnumerable<StudyGoal> goals, string? excludedGoalId, int count) =>
        goals.Where(g => g.IsActive && g.Id != excludedGoalId)
            .OrderByDescending(g => g.Status == GoalStatus.EnProgreso)
            .ThenByDescending(g => g.Priority)
            .ThenBy(g => Math.Max(0, g.EstimatedMinutes - g.StudiedMinutes))
            .ThenBy(g => g.Title, StringComparer.CurrentCulture)
            .Take(count)
            .ToList();

    // --- Amigos ahora ---

    /// <summary>
    /// Se escucha al servicio de salas solo si ya existe o si hay una sala activa: Hoy no crea en el arranque el servicio ni
    /// <c>Conexion</c>. Primero datos locales y después la red: aquí solo se lee la caché del servicio, sin peticiones.
    /// </summary>
    private void SubscribeRooms()
    {
        if (_subscribedRooms is not null || _rooms is null) return;
        if (!_rooms.IsValueCreated && _roomGate is { HasActiveRoom: false }) return;
        _subscribedRooms = _rooms.Value;
        _subscribedRooms.StateChanged += OnRoomsStateChanged;
    }

    private void UnsubscribeRooms()
    {
        if (_subscribedRooms is null) return;
        _subscribedRooms.StateChanged -= OnRoomsStateChanged;
        _subscribedRooms = null;
    }

    /// <summary>
    /// Lee la caché del servicio de salas (sin red) y notifica solo lo que ha cambiado: la lista de avatares se conserva
    /// si es igual a la anterior para no recrear el montón. Mientras haya sala y Hoy esté visible, un reloj local
    /// recalcula la fase, que se deriva de la hora.
    /// </summary>
    private void RefreshFriendsNow()
    {
        var rooms = _subscribedRooms;
        var previous = _friendsNow;
        var next = rooms is { HasActiveRoom: true, Current: { IsEnded: false } room }
            ? DescribeFriendsNow(room, rooms.CurrentPhase)
            : null;
        if (next is not null && previous is not null && next.Avatars.SequenceEqual(previous.Avatars))
            next = next with { Avatars = previous.Avatars };
        _friendsNow = next;

        if (previous is null != next is null)
        {
            OnPropertyChanged(nameof(HasFriendsNow));
            OpenRoomCommand.NotifyCanExecuteChanged();
        }
        if (!ReferenceEquals(previous?.Avatars, next?.Avatars)) OnPropertyChanged(nameof(FriendsNowAvatars));
        if (previous?.Overflow != next?.Overflow)
        {
            OnPropertyChanged(nameof(FriendsNowOverflow));
            OnPropertyChanged(nameof(HasFriendsNowOverflow));
        }
        if (previous?.Text != next?.Text) OnPropertyChanged(nameof(FriendsNowText));
        if (previous?.Phase != next?.Phase) OnPropertyChanged(nameof(FriendsNowPhase));

        if (next is not null && _isVisible) StartFriendsClock();
        else StopFriendsClock();
    }

    private void StartFriendsClock()
    {
        if (_friendsClockCts is not null) return;
        _friendsClockCts = new CancellationTokenSource();
        _ = RunFriendsClockAsync(_friendsClockCts.Token);
    }

    private void StopFriendsClock()
    {
        _friendsClockCts?.Cancel();
        _friendsClockCts?.Dispose();
        _friendsClockCts = null;
    }

    private async Task RunFriendsClockAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(FriendsPhaseInterval, _time);
        try
        {
            // RefreshFriendsNow para el reloj si la sala termina; se vuelve al contexto de la UI capturado al aparecer.
            while (await timer.WaitForNextTickAsync(token))
                RunOnUi(static vm => { if (vm._isVisible) vm.RefreshFriendsNow(); });
        }
        catch (OperationCanceledException)
        {
            // El reloj de la fase se detiene al salir de Hoy o al terminar la sala.
        }
    }

    /// <summary>
    /// Montón y texto de «Amigos ahora» con las personas de la propia sala (la API no dice qué amigos estudian fuera de
    /// ella). Cuentan las demás personas conectadas; sin nadie más, el montón muestra el propio avatar.
    /// </summary>
    internal static FriendsNowState DescribeFriendsNow(RoomState room, RoomPhase phase)
    {
        var phaseText = RoomMessages.PhaseText(room.Status, phase, room.Plan.Blocks);
        // La copia local (tras reiniciar la app) aún no tiene participantes: no se dice que no haya nadie.
        if (room.IsFromCache)
            return new FriendsNowState([], 0, AppResources.Main_FriendsNowInRoom, phaseText);

        var others = room.Participants.Where(p => !p.IsMe && p.Presence != RoomPresence.Disconnected).ToList();
        var culture = CultureInfo.CurrentCulture;
        var text = others.Count switch
        {
            0 => AppResources.Main_FriendsNowAlone,
            1 => string.Format(culture, AppResources.Main_FriendsNowOne, others[0].DisplayName),
            2 => string.Format(culture, AppResources.Main_FriendsNowTwo, others[0].DisplayName, others[1].DisplayName),
            _ => string.Format(culture, AppResources.Main_FriendsNowMany, others[0].DisplayName, others.Count - 1),
        };
        var people = others.Count > 0 ? others : room.Participants.Where(p => p.IsMe).ToList();
        var avatars = people.Take(MaxStackedAvatars)
            .Select(p => new FriendAvatarItem(p.DisplayName, AvatarView.SeedFor(p.AccountId), p.IsMe))
            .ToList();
        return new FriendsNowState(avatars, people.Count - avatars.Count, text, phaseText);
    }

    private Task OpenRoomAsync() =>
        _subscribedRooms?.Current is { } room
            ? _navigation.GoToAsync(RoomViewModel.Route, RoomViewModel.BuildParameters(room.Id))
            : Task.CompletedTask;

    // --- Reloj de la sesión en curso ---

    private void RefreshActiveSessionClock()
    {
        // El reloj muestra la duración total de la sesión; los minutos, solo lo estudiado (sin descansos Pomodoro).
        var elapsed = _session.Elapsed;
        ActiveSessionElapsed = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        var wasForgotten = Forgotten.IsVisible;
        Forgotten.Refresh();
        if (Forgotten.IsVisible != wasForgotten) OnPropertyChanged(nameof(ActiveSessionStatus));
        var minutes = StudyStatsService.ToMinutes(_activeGoalStudiedSeconds + (int)_session.StudiedOf(elapsed).TotalSeconds);
        ActiveSessionMinutes = _session.Goal is { } goal ? string.Format(CultureInfo.CurrentCulture, AppResources.StudyGoal_ProgressLabel, minutes, goal.EstimatedMinutes) : string.Empty;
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
        using var timer = new PeriodicTimer(ClockInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) RefreshActiveSessionClock();
        }
        catch (OperationCanceledException)
        {
            // El reloj se detiene al salir de Hoy.
        }
    }

    // Los minutos del bloque van con parámetros de un solo uso (SessionViewModel.MinutesParameter).
    private Task OpenSessionAsync(StudyGoal goal, int? minutes) => minutes is { } value
        ? _navigation.GoToAsync(StudyPlanViewModel.SessionRoute, new ShellNavigationQueryParameters
        {
            [SessionViewModel.GoalParameter] = goal,
            [SessionViewModel.MinutesParameter] = value
        })
        : OpenSessionAsync(goal);

    private Task OpenSessionAsync(StudyGoal? goal) =>
        goal is null
            ? Task.CompletedTask
            : _navigation.GoToAsync(StudyPlanViewModel.SessionRoute, new Dictionary<string, object> { [SessionViewModel.GoalParameter] = goal });

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "No se pudo navegar desde Hoy.");
        return Task.CompletedTask;
    }
}

/// <summary>Fila de «Para estudiar hoy» (y «Siguiente objetivo»): el objetivo y el nombre de su tema.</summary>
public sealed record TodayGoalItem(StudyGoal Goal, string Topic)
{
    /// <summary>«Estudiar LINQ»: el botón de cada fila dice de qué objetivo es.</summary>
    public string StudyDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Main_StudyGoalDescription, Goal.Title);
}

/// <summary>Avatar del montón de «Amigos ahora». La semilla es el Id público de la cuenta.</summary>
public sealed record FriendAvatarItem(string Name, string Seed, bool IsSelf);

/// <summary>Contenido de «Amigos ahora».</summary>
/// <param name="Overflow">Personas que no caben en el montón («+N»).</param>
/// <param name="Phase">Bloque de la sala en este momento.</param>
public sealed record FriendsNowState(IReadOnlyList<FriendAvatarItem> Avatars, int Overflow, string Text, string Phase);
