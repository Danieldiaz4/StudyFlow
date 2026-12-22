using System.Collections.ObjectModel;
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
/// ViewModel de <c>RoomsPage</c> («Salas de estudio»). Si hay una sala seguida en este dispositivo ofrece «Volver a la sala»;
/// si no, «Crear sala» (plan con la duración total calculada en vivo y la validación de <see cref="RoomPlan"/>) y «Unirme con
/// un código». En los dos casos se elige el objetivo local activo al que se apunta el estudio. Con una sesión local iniciada
/// no se puede entrar: lo explica y ofrece «Ir a la sesión». Escucha <see cref="IRoomsService.StateChanged"/> mientras la
/// página está visible.
/// </summary>
public sealed class RoomsViewModel : BaseViewModel
{
    public const string Route = "salas";
    public const int DefaultStudyMinutes = 25;
    public const int DefaultBreakMinutes = 5;
    public const int DefaultBlocks = 4;
    public static string NotNumberMessage => AppResources.Rooms_NotNumber;
    public static string ChooseGoalMessage => AppResources.Rooms_ChooseGoal;
    public static string NoGoalsMessage => AppResources.Rooms_NoGoals;
    public static string GoalsFailedMessage => AppResources.Rooms_GoalsFailed;
    public static string OtherDeviceRoomMessage => AppResources.Rooms_OtherDeviceRoom;
    public static string LeaveUntrackedTitle => AppResources.Rooms_LeaveUntrackedTitle;
    public static string LeaveUntrackedMessage => AppResources.Rooms_LeaveUntrackedMessage;
    public static string LeaveUntrackedAction => AppResources.Rooms_LeaveUntrackedAction;
    public static string LeaveUntrackedFailedTitle => AppResources.Rooms_LeaveUntrackedFailedTitle;
    public static string LeftUntrackedAnnouncement => AppResources.Rooms_LeftUntrackedAnnouncement;
    public static string LeavingDescription => AppResources.Rooms_LeavingDescription;
    public static string CreatingDescription => AppResources.Rooms_CreatingDescription;
    public static string JoiningDescription => AppResources.Rooms_JoiningDescription;
    public static string LoadingDescription => AppResources.Rooms_LoadingDescription;
    public static string CreatedAnnouncement => AppResources.Rooms_CreatedAnnouncement;
    public static string JoinedAnnouncement => AppResources.Rooms_JoinedAnnouncement;
    public static string NavigationFailedMessage => AppResources.Rooms_NavigationFailed;

    private readonly IRoomsService _rooms;
    private readonly DBManager _db;
    private readonly StudySessionService _session;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<RoomsViewModel> _logger;
    private readonly IDialogService? _dialogs;

    private SynchronizationContext? _uiContext;
    // Sala abierta de la cuenta que este dispositivo no sigue (HasOtherDeviceRoom).
    private Guid? _untrackedRoomId;
    private CancellationTokenSource? _loadCts;
    private bool _isVisible;
    private bool _loaded;
    private bool _requiresSignIn;
    private string _signInMessage = RoomMessages.NotSignedInMessage;
    private bool _hasOtherDeviceRoom;
    private bool _goalsFailed;
    private string _busyDescription = LoadingDescription;
    private RoomGoalOption? _selectedGoal;
    private string? _goalError;
    private string _studyMinutesText = DefaultStudyMinutes.ToString(CultureInfo.InvariantCulture);
    private string _breakMinutesText = DefaultBreakMinutes.ToString(CultureInfo.InvariantCulture);
    private string _blocksText = DefaultBlocks.ToString(CultureInfo.InvariantCulture);
    private string? _studyError;
    private string? _breakError;
    private string? _blocksError;
    private string? _totalError;
    private string _joinCode = string.Empty;
    private string? _joinCodeError;
    private string? _finishedNotice;
    private RoomFormMode _formMode;
    private bool _isOffline;
    private const int MaxStackedFaces = 3;

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }
    /// <summary>Pestañas superiores de Juntos (solo se ven en escritorio).</summary>
    public TogetherTabsModel TogetherTabs { get; }

    /// <param name="dialogs">Confirmación de «Salir de esa sala»; sin él se sale sin preguntar (tests).</param>
    public RoomsViewModel(IRoomsService rooms, DBManager db, StudySessionService session, INavigationService navigation,
        IAccessibilityAnnouncer announcer, ILogger<RoomsViewModel> logger, IDialogService? dialogs = null,
        UserAvatarModel? currentUser = null)
    {
        CurrentUser = currentUser;
        TogetherTabs = new TogetherTabsModel(navigation, Route, OnTabNavigationErrorAsync);
        _rooms = rooms;
        _db = db;
        _session = session;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _dialogs = dialogs;
        OpenUntrackedRoomCommand = new AsyncRelayCommand(OpenUntrackedRoomAsync, OnNavigationErrorAsync, () => !IsBusy && HasOtherDeviceRoom);
        LeaveUntrackedRoomCommand = new AsyncRelayCommand(LeaveUntrackedRoomAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && HasOtherDeviceRoom);
        CreateCommand = new AsyncRelayCommand(CreateAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && ShowForms);
        JoinCommand = new AsyncRelayCommand(JoinAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && ShowForms);
        ShowCreateFormCommand = new RelayCommand(() => FormMode = RoomFormMode.Create);
        ShowJoinFormCommand = new RelayCommand(() => FormMode = RoomFormMode.Join);
        CancelFormCommand = new RelayCommand(() => FormMode = RoomFormMode.None);
        OpenRoomCommand = new AsyncRelayCommand(OpenCurrentRoomAsync, OnNavigationErrorAsync, () => HasOpenRoom);
        GoToSessionCommand = new AsyncRelayCommand(GoToSessionAsync, OnNavigationErrorAsync, () => HasLocalSession);
        OpenPlanCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(AppRoutes.Plan), OnNavigationErrorAsync);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnNavigationErrorAsync);
        RetryCommand = new AsyncRelayCommand(LoadAsync, OnUnexpectedErrorAsync, () => !IsBusy);
        Validate();
    }

    // ===================== Estado general =====================

    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) { NotifyState(); OnPropertyChanged(nameof(IsSessionExpired)); } }
    }

    public string SignInMessage
    {
        get => _signInMessage;
        private set { if (SetProperty(ref _signInMessage, value)) OnPropertyChanged(nameof(IsSessionExpired)); }
    }

    /// <summary>Hay cuenta pero la sesión caducó: la bienvenida de Juntos pide volver a entrar en vez de crear una cuenta.</summary>
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == RoomMessages.SessionExpiredMessage;

    /// <summary>Hay una sala seguida en este dispositivo: se ofrece «Volver a la sala» en lugar de los formularios.</summary>
    public bool HasOpenRoom => !RequiresSignIn && _rooms.HasActiveRoom && _rooms.Current is not null;

    /// <summary>Resumen de la sala abierta: «Estudio · bloque 2 de 4».</summary>
    public string OpenRoomText => _rooms.Current is { } room
        ? RoomMessages.PhaseText(room.Status, _rooms.CurrentPhase, room.Plan.Blocks)
        : string.Empty;

    /// <summary>La cuenta tiene una sala abierta que este dispositivo no sigue (p. ej. se entró desde otro): «Abrir» o «Salir».</summary>
    public bool HasOtherDeviceRoom
    {
        get => _hasOtherDeviceRoom;
        private set { if (SetProperty(ref _hasOtherDeviceRoom, value)) NotifyState(); }
    }

    /// <summary>Hay una sesión de estudio local iniciada: no se puede entrar en una sala.</summary>
    public bool HasLocalSession => !RequiresSignIn && !HasOpenRoom && _session.HasStarted;

    /// <summary>«Tienes una sesión de “Repasar async” iniciada…».</summary>
    public string LocalSessionMessage => _session.Goal is { } goal && !string.IsNullOrWhiteSpace(goal.Title)
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_LocalSessionWithGoal, goal.Title.Trim())
        : RoomMessages.LocalSessionActiveMessage;

    /// <summary>Se puede crear una sala o unirse con un código (no hay sala abierta ni sesión local).</summary>
    public bool ShowForms => _loaded && !RequiresSignIn && !HasOpenRoom && !HasOtherDeviceRoom && !HasLocalSession;

    /// <summary>Formulario abierto: ninguno (estado vacío con las dos opciones), crear o unirse.</summary>
    public RoomFormMode FormMode
    {
        get => _formMode;
        private set { if (SetProperty(ref _formMode, value)) NotifyForms(); }
    }

    /// <summary>Estado vacío (§12): sin sala, «Crear sala» como acción principal y «Unirme con un código».</summary>
    public bool ShowEmptyChoice => ShowForms && FormMode == RoomFormMode.None;
    public bool ShowCreateForm => ShowForms && FormMode == RoomFormMode.Create;
    public bool ShowJoinForm => ShowForms && FormMode == RoomFormMode.Join;
    /// <summary>Qué se comparte y el objetivo: con cualquiera de los dos formularios abierto.</summary>
    public bool ShowGoalSection => ShowCreateForm || ShowJoinForm;

    /// <summary>
    /// Sin conexión al comprobar la sala (§12): crear, unirse y salir de otra sala se deshabilitan y lo dicen; volver a la
    /// sala guardada sigue disponible.
    /// </summary>
    public bool IsOffline
    {
        get => _isOffline;
        private set
        {
            if (!SetProperty(ref _isOffline, value)) return;
            OnPropertyChanged(nameof(ShowOfflineNotice));
            NotifyCommands();
        }
    }

    /// <summary>
    /// Caras de la sala abierta (montón de 32), si el estado local ya trae participantes: hasta 3 y «+N». Se calculan al
    /// refrescar el estado (<see cref="RefreshOpenRoomSummary"/>), no en cada lectura.
    /// </summary>
    public IReadOnlyList<RoomParticipantEntry> OpenRoomFaces { get; private set; } = [];

    public bool HasOpenRoomFaces => OpenRoomFaces.Count > 0;

    /// <summary>«+2» si hay más personas de las que caben en el montón.</summary>
    public string OpenRoomOverflowText { get; private set; } = string.Empty;

    public bool HasOpenRoomOverflow => OpenRoomOverflowText.Length > 0;

    /// <summary>«En la sala: Ana, Bea y 2 más» sin contar a la propia persona (el montón es decorativo; esto lo dice con palabras).</summary>
    public string OpenRoomPeopleText { get; private set; } = string.Empty;

    public bool HasOpenRoomPeople => OpenRoomPeopleText.Length > 0;

    public string BusyDescription
    {
        get => _busyDescription;
        private set => SetProperty(ref _busyDescription, value);
    }

    /// <summary>Resumen de una participación cerrada al comprobar la sala (p. ej. terminó con la app cerrada).</summary>
    public string? FinishedNotice
    {
        get => _finishedNotice;
        private set { if (SetProperty(ref _finishedNotice, value)) OnPropertyChanged(nameof(HasFinishedNotice)); }
    }

    public bool HasFinishedNotice => !string.IsNullOrEmpty(FinishedNotice);

    /// <summary>Formulario editable (sin operación en curso).</summary>
    public bool IsIdle => !IsBusy;

    // ===================== Objetivo =====================

    /// <summary>Objetivos activos (por empezar o en progreso), por tema y título.</summary>
    public ObservableCollection<RoomGoalOption> Goals { get; } = [];

    public bool HasGoals => Goals.Count > 0;

    /// <summary>No hay objetivos activos (y se pudieron cargar).</summary>
    public bool ShowNoGoals => ShowForms && !_goalsFailed && Goals.Count == 0;

    public bool ShowGoalsFailed => ShowForms && _goalsFailed;

    public RoomGoalOption? SelectedGoal
    {
        get => _selectedGoal;
        set { if (SetProperty(ref _selectedGoal, value)) GoalError = null; }
    }

    public string? GoalError
    {
        get => _goalError;
        private set { if (SetProperty(ref _goalError, value)) OnPropertyChanged(nameof(HasGoalError)); }
    }

    public bool HasGoalError => !string.IsNullOrEmpty(GoalError);

    // ===================== Crear sala =====================

    public string StudyMinutesText
    {
        get => _studyMinutesText;
        set { if (SetProperty(ref _studyMinutesText, value ?? string.Empty)) Validate(); }
    }

    public string BreakMinutesText
    {
        get => _breakMinutesText;
        set { if (SetProperty(ref _breakMinutesText, value ?? string.Empty)) Validate(); }
    }

    public string BlocksText
    {
        get => _blocksText;
        set { if (SetProperty(ref _blocksText, value ?? string.Empty)) Validate(); }
    }

    public string? StudyError { get => _studyError; private set { if (SetProperty(ref _studyError, value)) OnPropertyChanged(nameof(HasStudyError)); } }
    public bool HasStudyError => !string.IsNullOrEmpty(StudyError);
    public string? BreakError { get => _breakError; private set { if (SetProperty(ref _breakError, value)) OnPropertyChanged(nameof(HasBreakError)); } }
    public bool HasBreakError => !string.IsNullOrEmpty(BreakError);
    public string? BlocksError { get => _blocksError; private set { if (SetProperty(ref _blocksError, value)) OnPropertyChanged(nameof(HasBlocksError)); } }
    public bool HasBlocksError => !string.IsNullOrEmpty(BlocksError);
    public string? TotalError { get => _totalError; private set { if (SetProperty(ref _totalError, value)) OnPropertyChanged(nameof(HasTotalError)); } }
    public bool HasTotalError => !string.IsNullOrEmpty(TotalError);

    /// <summary>El plan escrito es válido.</summary>
    public bool IsPlanValid => !HasStudyError && !HasBreakError && !HasBlocksError && !HasTotalError;

    /// <summary>«Duración total: 1 h 55 min» (en vivo; vacío si algún campo no es un número).</summary>
    public string TotalText => ParsePlan() is { } plan
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_TotalDuration,
            RoomMessages.FormatMinutes(RoomPlan.GetTotalMinutes(plan.StudyMinutes, plan.BreakMinutes, plan.Blocks)))
        : string.Empty;

    public bool HasTotalText => TotalText.Length > 0;

    public static string StudyRangeText => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_MinutesRange,
        RoomPlan.MinStudyMinutes, RoomPlan.MaxStudyMinutes);
    public static string BreakRangeText => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_MinutesRange,
        RoomPlan.MinBreakMinutes, RoomPlan.MaxBreakMinutes);
    public static string BlocksRangeText => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_BlocksRange,
        RoomPlan.MinBlocks, RoomPlan.MaxBlocks);
    public static string TotalLimitText => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_TotalLimit,
        RoomPlan.MaxTotalMinutes / 60);

    // ===================== Unirse =====================

    public string JoinCode
    {
        get => _joinCode;
        set { if (SetProperty(ref _joinCode, value ?? string.Empty)) JoinCodeError = null; }
    }

    public string? JoinCodeError
    {
        get => _joinCodeError;
        private set { if (SetProperty(ref _joinCodeError, value)) OnPropertyChanged(nameof(HasJoinCodeError)); }
    }

    public bool HasJoinCodeError => !string.IsNullOrEmpty(JoinCodeError);

    // ===================== Comandos =====================

    public AsyncRelayCommand CreateCommand { get; }
    public AsyncRelayCommand JoinCommand { get; }
    /// <summary>«Volver a la sala».</summary>
    public AsyncRelayCommand OpenRoomCommand { get; }
    /// <summary>«Ir a la sesión» (sesión local iniciada).</summary>
    public AsyncRelayCommand GoToSessionCommand { get; }
    /// <summary>«Abrir la sala» que este dispositivo no sigue (la sala funciona sin guardar estudio aquí).</summary>
    public AsyncRelayCommand OpenUntrackedRoomCommand { get; }
    /// <summary>«Salir de esa sala» (salida en el servidor).</summary>
    public AsyncRelayCommand LeaveUntrackedRoomCommand { get; }
    public RelayCommand ShowCreateFormCommand { get; }
    public RelayCommand ShowJoinFormCommand { get; }
    /// <summary>«Cancelar»: cierra el formulario y vuelve al estado vacío.</summary>
    public RelayCommand CancelFormCommand { get; }

    /// <summary>Aviso «Sin conexión» de crear y unirse: solo sin sala abierta (con ella se puede volver sin red).</summary>
    public bool ShowOfflineNotice => IsOffline && !HasOpenRoom;
    public AsyncRelayCommand OpenPlanCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }

    // ===================== Ciclo de vida =====================

    /// <summary>Al aparecer: escucha la sala, comprueba la sesión local y la sala abierta, y carga los objetivos activos.</summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _rooms.StateChanged -= OnRoomsStateChanged;
        _rooms.StateChanged += OnRoomsStateChanged;
        return LoadAsync();
    }

    /// <summary>Al salir: deja de escuchar y cancela la comprobación en curso. Crear o unirse no se cancela (el servidor puede haberlo hecho).</summary>
    public void Suspend()
    {
        _isVisible = false;
        _rooms.StateChanged -= OnRoomsStateChanged;
        _loadCts?.Cancel();
    }

    private void OnRoomsStateChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleRoomsStateChanged();
        else context.Post(static state => ((RoomsViewModel)state!).HandleRoomsStateChanged(), this);
    }

    private void HandleRoomsStateChanged()
    {
        if (!_isVisible) return;
        if (HasOpenRoom)
        {
            _untrackedRoomId = null;
            HasOtherDeviceRoom = false;
        }
        NotifyState();
    }

    private async Task LoadAsync()
    {
        if (IsBusy) return;
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        BusyDescription = LoadingDescription;
        SetBusy(true);
        ErrorMessage = null;
        try
        {
            await RestoreLocalSessionAsync();
            var goals = LoadGoalsAsync();
            var current = _rooms.GetCurrentAsync(cts.Token);
            await Task.WhenAll(goals, current);
            if (cts.IsCancellationRequested) return;
            await ApplyCurrentAsync(await current);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Comprobación de las salas cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado al comprobar las salas.");
            if (!cts.IsCancellationRequested) ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) _loadCts = null;
            cts.Dispose();
            _loaded = true;
            SetBusy(false);
            NotifyState();
        }
    }

    /// <summary>Tras reiniciar la app, la sesión local en curso se recupera de SQLite antes de comprobar si bloquea la sala.</summary>
    private async Task RestoreLocalSessionAsync()
    {
        try
        {
            await _session.RestoreAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo recuperar la sesión local antes de abrir las salas.");
        }
    }

    private async Task ApplyCurrentAsync(RoomsResult<RoomState?> result)
    {
        if (result.Finished is { } finished) await ShowFinishedNoticeAsync(finished);
        switch (result.Status)
        {
            case RoomsResultStatus.Success:
                RequiresSignIn = false;
                IsOffline = false;
                _untrackedRoomId = result.Value is { GoalId: null } room && !_rooms.HasActiveRoom ? room.Id : null;
                HasOtherDeviceRoom = _untrackedRoomId is not null;
                return;
            case RoomsResultStatus.NotSignedIn:
                ShowSignInRequired(RoomMessages.NotSignedInMessage);
                return;
            case RoomsResultStatus.SessionExpired:
                ShowSignInRequired(RoomMessages.SessionExpiredMessage);
                return;
            default:
                // Sin red se puede volver a la sala guardada; crear o unirse fallará con su propio mensaje.
                RequiresSignIn = false;
                IsOffline = RoomMessages.IsConnectivityFailure(result.Status);
                if (!HasOpenRoom && !IsOffline) ErrorMessage = RoomMessages.DescribeFailure(result);
                return;
        }
    }

    private void ShowSignInRequired(string message)
    {
        IsOffline = false;
        SignInMessage = message;
        RequiresSignIn = true;
    }

    private async Task ShowFinishedNoticeAsync(RoomFinishSummary finished)
    {
        var title = await GetGoalTitleAsync(finished.GoalId);
        var notice = string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_FinishedNotice,
            RoomMessages.SummaryText(finished.StudiedMinutes, title), RoomMessages.FinishReasonText(finished.Reason, finished.EndReason));
        // Hubo estudio pero el objetivo ya no existe: se explica por qué no aparece en el historial.
        if (finished.Session is null && finished.Studied >= TimeSpan.FromSeconds(1)) notice += $" {RoomMessages.SavedText(finished)}";
        FinishedNotice = notice;
    }

    private async Task<string?> GetGoalTitleAsync(string goalId)
    {
        if (Goals.FirstOrDefault(g => g.Id == goalId) is { } option) return option.Title;
        try
        {
            return (await _db.GetGoalAsync(goalId))?.Title;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer el objetivo de la sala terminada.");
            return null;
        }
    }

    /// <summary>Objetivos activos con el nombre de su tema; conserva la elección si sigue disponible.</summary>
    private async Task LoadGoalsAsync()
    {
        try
        {
            var goalsTask = _db.GetGoalsAsync();
            var topicsTask = _db.GetTopicsAsync();
            await Task.WhenAll(goalsTask, topicsTask);
            var topics = (await topicsTask).ToDictionary(t => t.Id, t => t.Name, StringComparer.Ordinal);
            var options = (await goalsTask)
                .Where(g => g.IsActive)
                .Select(g => new RoomGoalOption(g.Id, g.Title, topics.GetValueOrDefault(g.TopicId)))
                .OrderBy(o => o.TopicName ?? string.Empty, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
                .ThenBy(o => o.Title, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true))
                .ToList();
            ApplyGoals(options);
            _goalsFailed = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudieron cargar los objetivos para la sala.");
            _goalsFailed = true;
        }
        NotifyGoals();
    }

    private void ApplyGoals(IReadOnlyList<RoomGoalOption> options)
    {
        var selectedId = SelectedGoal?.Id;
        Goals.Clear();
        foreach (var option in options) Goals.Add(option);
        // Con un solo objetivo activo se elige solo; con varios, la persona lo elige (no se adivina).
        SelectedGoal = Goals.FirstOrDefault(g => g.Id == selectedId) ?? (Goals.Count == 1 ? Goals[0] : null);
    }

    // ===================== Validación =====================

    private RoomPlan? ParsePlan() =>
        TryParse(StudyMinutesText, out var study) && TryParse(BreakMinutesText, out var pause) && TryParse(BlocksText, out var blocks)
            ? new RoomPlan(study, pause, blocks)
            : null;

    private static bool TryParse(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value);

    /// <summary>Valida en vivo con <see cref="RoomPlan.Validate"/>: errores por campo y el límite de duración total.</summary>
    private void Validate()
    {
        var studyOk = TryParse(StudyMinutesText, out var study);
        var breakOk = TryParse(BreakMinutesText, out var pause);
        var blocksOk = TryParse(BlocksText, out var blocks);
        var errors = RoomPlan.Validate(studyOk ? study : RoomPlan.MinStudyMinutes, breakOk ? pause : RoomPlan.MinBreakMinutes,
            blocksOk ? blocks : RoomPlan.MinBlocks);
        StudyError = !studyOk ? NotNumberMessage : errors.GetValueOrDefault(RoomFields.StudyMinutes);
        BreakError = !breakOk ? NotNumberMessage : errors.GetValueOrDefault(RoomFields.BreakMinutes);
        BlocksError = !blocksOk ? NotNumberMessage : errors.GetValueOrDefault(RoomFields.Blocks);
        TotalError = studyOk && breakOk && blocksOk ? errors.GetValueOrDefault(RoomFields.Total) : null;
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(HasTotalText));
        OnPropertyChanged(nameof(IsPlanValid));
    }

    private bool CheckGoal()
    {
        if (SelectedGoal is not null) return true;
        GoalError = Goals.Count == 0 ? NoGoalsMessage : ChooseGoalMessage;
        return false;
    }

    // ===================== Acciones =====================

    private async Task CreateAsync()
    {
        if (IsBusy || !ShowForms) return;
        ErrorMessage = null;
        Validate();
        var goalOk = CheckGoal();
        if (!IsPlanValid || !goalOk || ParsePlan() is not { } plan)
        {
            _announcer.Announce(FriendsViewModel.CheckDataMessage);
            return;
        }
        await EnterAsync(() => _rooms.CreateRoomAsync(plan, SelectedGoal!.Id), CreatingDescription, CreatedAnnouncement);
    }

    private async Task JoinAsync()
    {
        if (IsBusy || !ShowForms) return;
        ErrorMessage = null;
        var codeError = FriendRules.ValidateInvitationCode(FriendRules.NormalizeInvitationCode(JoinCode));
        JoinCodeError = codeError;
        var goalOk = CheckGoal();
        if (codeError is not null || !goalOk)
        {
            _announcer.Announce(codeError ?? GoalError ?? FriendsViewModel.CheckDataMessage);
            return;
        }
        await EnterAsync(() => _rooms.JoinAsync(JoinCode, SelectedGoal!.Id), JoiningDescription, JoinedAnnouncement);
    }

    /// <summary>Crea o se une; con éxito abre la sala. Los fallos se muestran junto al campo o en el aviso general.</summary>
    private async Task EnterAsync(Func<Task<RoomsResult<RoomState>>> call, string busyDescription, string announcement)
    {
        BusyDescription = busyDescription;
        SetBusy(true);
        try
        {
            var result = await call();
            if (result.Value is { } room && result.Status is RoomsResultStatus.Success or RoomsResultStatus.LocalStorageFailed)
            {
                _announcer.Announce(announcement);
                if (result.Status == RoomsResultStatus.LocalStorageFailed) ErrorMessage = RoomMessages.LocalStorageFailedMessage;
                await OpenRoomAsync(room.Id);
                return;
            }
            await ApplyEnterFailureAsync(result);
        }
        finally
        {
            SetBusy(false);
            NotifyState();
        }
    }

    private async Task ApplyEnterFailureAsync(RoomsResult result)
    {
        switch (result.Status)
        {
            case RoomsResultStatus.ValidationFailed:
                StudyError = RoomMessages.FieldError(result, RoomFields.StudyMinutes) ?? StudyError;
                BreakError = RoomMessages.FieldError(result, RoomFields.BreakMinutes) ?? BreakError;
                BlocksError = RoomMessages.FieldError(result, RoomFields.Blocks) ?? BlocksError;
                TotalError = RoomMessages.FieldError(result, RoomFields.Total) ?? TotalError;
                JoinCodeError = RoomMessages.FieldError(result, RoomFields.Code) ?? JoinCodeError;
                GoalError = RoomMessages.FieldError(result, RoomFields.GoalId) ?? GoalError;
                OnPropertyChanged(nameof(IsPlanValid));
                if (!HasStudyError && !HasBreakError && !HasBlocksError && !HasTotalError && !HasJoinCodeError && !HasGoalError)
                    ErrorMessage = FriendsViewModel.CheckDataMessage;
                _announcer.Announce(FriendsViewModel.CheckDataMessage);
                return;
            case RoomsResultStatus.GoalNotAvailable:
                GoalError = RoomMessages.FieldError(result, RoomFields.GoalId) ?? RoomMessages.GoalNotAvailableMessage;
                await LoadGoalsAsync();
                _announcer.Announce(GoalError);
                return;
            case RoomsResultStatus.InvalidCode:
                JoinCodeError = RoomMessages.InvalidCodeMessage;
                _announcer.Announce(JoinCodeError);
                return;
            case RoomsResultStatus.NotSignedIn:
                ShowSignInRequired(RoomMessages.NotSignedInMessage);
                return;
            case RoomsResultStatus.SessionExpired:
                ShowSignInRequired(RoomMessages.SessionExpiredMessage);
                return;
            case RoomsResultStatus.LocalSessionActive:
            case RoomsResultStatus.AlreadyInRoom:
                // El aviso («Ir a la sesión» o «Volver a la sala») sustituye a los formularios.
                NotifyState();
                if (!HasLocalSession && !HasOpenRoom) ErrorMessage = RoomMessages.DescribeFailure(result);
                _announcer.Announce(RoomMessages.DescribeFailure(result));
                return;
            default:
                ErrorMessage = RoomMessages.DescribeFailure(result);
                _announcer.Announce(ErrorMessage);
                return;
        }
    }

    private Task OpenCurrentRoomAsync() =>
        _rooms.Current is { } room ? OpenRoomAsync(room.Id) : Task.CompletedTask;

    private async Task OpenRoomAsync(Guid roomId)
    {
        if (!_isVisible) return;
        try
        {
            await _navigation.GoToAsync(RoomViewModel.Route, RoomViewModel.BuildParameters(roomId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo abrir la sala.");
            ErrorMessage = NavigationFailedMessage;
        }
    }

    private Task OpenUntrackedRoomAsync() =>
        _untrackedRoomId is { } roomId ? OpenRoomAsync(roomId) : Task.CompletedTask;

    /// <summary>Sale en el servidor de la sala que este dispositivo no sigue; después se pueden usar los formularios.</summary>
    private async Task LeaveUntrackedRoomAsync()
    {
        if (IsBusy || _untrackedRoomId is not { } roomId) return;
        if (_dialogs is not null &&
            !await _dialogs.ConfirmAsync(LeaveUntrackedTitle, LeaveUntrackedMessage, LeaveUntrackedAction, RoomViewModel.CancelText))
            return;
        if (IsBusy || _untrackedRoomId != roomId) return;
        ErrorMessage = null;
        BusyDescription = LeavingDescription;
        SetBusy(true);
        try
        {
            var result = await _rooms.LeaveAsync(roomId);
            if (result.Status is RoomsResultStatus.Success or RoomsResultStatus.NotFound or RoomsResultStatus.LocalStorageFailed)
            {
                // NotFound: ya no estaba en ella.
                _untrackedRoomId = null;
                HasOtherDeviceRoom = false;
                _announcer.Announce(LeftUntrackedAnnouncement);
                return;
            }
            var message = RoomMessages.DescribeFailure(result);
            if (_dialogs is not null) await _dialogs.ShowAlertAsync(LeaveUntrackedFailedTitle, message);
            else ErrorMessage = message;
        }
        finally
        {
            SetBusy(false);
            NotifyState();
        }
    }

    private Task GoToSessionAsync() =>
        _session.Goal is { } goal
            ? _navigation.GoToAsync(StudyPlanViewModel.SessionRoute, new Dictionary<string, object> { [SessionViewModel.GoalParameter] = goal })
            : Task.CompletedTask;

    // ===================== Utilidades =====================

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        CreateCommand.NotifyCanExecuteChanged();
        JoinCommand.NotifyCanExecuteChanged();
        OpenRoomCommand.NotifyCanExecuteChanged();
        OpenUntrackedRoomCommand.NotifyCanExecuteChanged();
        LeaveUntrackedRoomCommand.NotifyCanExecuteChanged();
        GoToSessionCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
    }

    private void NotifyGoals()
    {
        OnPropertyChanged(nameof(HasGoals));
        OnPropertyChanged(nameof(ShowNoGoals));
        OnPropertyChanged(nameof(ShowGoalsFailed));
    }

    /// <summary>Caras y nombres de la sala abierta, sacados del estado local del servicio (sin red).</summary>
    private void RefreshOpenRoomSummary()
    {
        var participants = HasOpenRoom && _rooms.Current is { } room ? room.Participants : [];
        OpenRoomFaces = participants.Take(MaxStackedFaces).Select(p => new RoomParticipantEntry(p, organizerView: false)).ToArray();
        OpenRoomOverflowText = participants.Count > MaxStackedFaces
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_FacesOverflow, participants.Count - MaxStackedFaces)
            : string.Empty;
        OpenRoomPeopleText = BuildPeopleText(participants.Where(p => !p.IsMe).Select(p => FriendEntry.NameOrDefault(p.DisplayName)).ToArray());
    }

    /// <summary>«En la sala: Ana», «… Ana y Bea» o «… Ana, Bea y 2 más»; vacío si no hay nadie más.</summary>
    internal static string BuildPeopleText(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_InRoomPeople, names[0]),
        2 => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_InRoomPeople_Two, names[0], names[1]),
        _ => string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_InRoomPeople_More, names[0], names[1], names.Count - 2)
    };

    private void NotifyState()
    {
        // Sin poder crear ni unirse (sala abierta, sesión local…), al volver se parte del estado vacío.
        if (!ShowForms) _formMode = RoomFormMode.None;
        RefreshOpenRoomSummary();
        OnPropertyChanged(nameof(HasOpenRoom));
        OnPropertyChanged(nameof(OpenRoomText));
        OnPropertyChanged(nameof(HasLocalSession));
        OnPropertyChanged(nameof(LocalSessionMessage));
        OnPropertyChanged(nameof(ShowForms));
        OnPropertyChanged(nameof(OpenRoomFaces));
        OnPropertyChanged(nameof(HasOpenRoomFaces));
        OnPropertyChanged(nameof(OpenRoomOverflowText));
        OnPropertyChanged(nameof(HasOpenRoomOverflow));
        OnPropertyChanged(nameof(OpenRoomPeopleText));
        OnPropertyChanged(nameof(HasOpenRoomPeople));
        OnPropertyChanged(nameof(ShowOfflineNotice));
        NotifyForms();
        NotifyGoals();
        NotifyCommands();
    }

    private void NotifyForms()
    {
        OnPropertyChanged(nameof(ShowEmptyChoice));
        OnPropertyChanged(nameof(ShowCreateForm));
        OnPropertyChanged(nameof(ShowJoinForm));
        OnPropertyChanged(nameof(ShowGoalSection));
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en las salas de estudio.");
        ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    // Barra de pestañas de Juntos en escritorio: mensaje propio, no el de la acción de la página.
    private Task OnTabNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo cambiar de pestaña en Juntos.");
        ErrorMessage = AppResources.Together_TabNavigationFailed;
        return Task.CompletedTask;
    }
    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo navegar desde las salas de estudio.");
        ErrorMessage = NavigationFailedMessage;
        return Task.CompletedTask;
    }
}

/// <summary>Formulario abierto en «Salas»: ninguno (estado vacío), crear o unirse.</summary>
public enum RoomFormMode
{
    None,
    Create,
    Join
}

/// <summary>Objetivo local activo que se puede elegir para guardar el estudio de la sala.</summary>
public sealed class RoomGoalOption(string id, string title, string? topicName)
{
    public string Id { get; } = id;
    public string Title { get; } = string.IsNullOrWhiteSpace(title) ? AppResources.Rooms_UntitledGoal : title.Trim();
    public string? TopicName { get; } = string.IsNullOrWhiteSpace(topicName) ? null : topicName.Trim();

    /// <summary>«Repasar async · C#» (lo muestra el <c>Picker</c>).</summary>
    public string Label => TopicName is null ? Title : $"{Title} · {TopicName}";

    public override string ToString() => Label;
}
