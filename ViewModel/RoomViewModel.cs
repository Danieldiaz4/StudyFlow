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
/// ViewModel de <c>RoomPage</c>: fase de la sala, cuenta atrás, tiempo total restante, código (organizador), participantes
/// con su estado y las acciones de cada rol. Recibe <see cref="RoomIdParameter"/> por navegación.
/// <para>
/// Mientras la página está visible y la app en primer plano consulta la sala con <see cref="IRoomsService.RefreshAsync"/>
/// (latido + estado) cada <see cref="PollInterval"/>; con fallos de red seguidos espera <see cref="FirstBackoff"/> y después
/// <see cref="MaxBackoff"/>. La cuenta atrás se repinta cada segundo con un <see cref="IDispatcherTimer"/> a partir de
/// <see cref="IRoomsService.CurrentPhase"/>, sin red. Al terminar muestra el resumen; con un 404 avisa y vuelve atrás.
/// </para>
/// </summary>
public sealed class RoomViewModel : BaseViewModel, IQueryAttributable
{
    public const string Route = "sala";
    public const string RoomIdParameter = "roomId";
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    /// <summary>Espera máxima aunque el servidor pida más con <c>Retry-After</c>.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(1);

    public static string DefaultTitle => AppResources.Room_DefaultTitle;
    public static string LoadingDescription => AppResources.Room_LoadingDescription;
    public static string UnknownMessage => AppResources.Room_UnknownMessage;
    public static string FromCacheText => AppResources.Room_FromCache;
    public static string CodeUnknownText => AppResources.Room_CodeUnknown;
    public static string ShareTitle => AppResources.Room_ShareTitle;
    public static string CopiedNotice => AppResources.Room_CopiedNotice;
    public static string RegeneratedNotice => AppResources.Room_RegeneratedNotice;
    public static string CancelText => AppResources.Common_Cancel;
    public static string StayText => AppResources.Room_Stay;

    // Confirmaciones.
    public static string LeaveTitle => AppResources.Room_LeaveTitle;
    public static string LeaveAction => AppResources.Room_LeaveAction;
    public static string LeaveAsOrganizerTitle => AppResources.Room_LeaveAsOrganizerTitle;
    public static string LeaveAsOrganizerAction => AppResources.Room_LeaveAsOrganizerAction;
    public static string LeaveAsOrganizerMessage => AppResources.Room_LeaveAsOrganizerMessage;
    public static string LeaveMessage => AppResources.Room_LeaveMessage;
    public static string EndTitle => AppResources.Room_EndTitle;
    public static string EndAction => AppResources.Room_EndAction;
    public static string EndMessage => AppResources.Room_EndMessage;
    public static string RegenerateTitle => AppResources.Room_RegenerateTitle;
    public static string RegenerateAction => AppResources.Room_RegenerateAction;
    public static string RegenerateMessage => AppResources.Room_RegenerateMessage;
    public static string RemoveAction => AppResources.Room_RemoveAction;

    // Fallos y avisos.
    public static string StartFailedTitle => AppResources.Room_StartFailedTitle;
    public static string PauseFailedTitle => AppResources.Room_PauseFailedTitle;
    public static string ResumeFailedTitle => AppResources.Room_ResumeFailedTitle;
    public static string EndFailedTitle => AppResources.Room_EndFailedTitle;
    public static string LeaveFailedTitle => AppResources.Room_LeaveFailedTitle;
    public static string RegenerateFailedTitle => AppResources.Room_RegenerateFailedTitle;
    public static string RemoveFailedTitle => AppResources.Room_RemoveFailedTitle;
    public static string StillCountingSuffix => AppResources.Room_StillCountingSuffix;
    public static string CopyFailedMessage => AppResources.Room_CopyFailed;
    public static string ShareFailedMessage => AppResources.Room_ShareFailed;
    public static string StartedAnnouncement => AppResources.Room_StartedAnnouncement;
    public static string PausedAnnouncement => AppResources.Room_PausedAnnouncement;
    public static string ResumedAnnouncement => AppResources.Room_ResumedAnnouncement;
    public static string RemovedAnnouncement => AppResources.Room_RemovedAnnouncement;

    private readonly IRoomsService _rooms;
    private readonly DBManager _db;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IShare _share;
    private readonly IClipboard _clipboard;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<RoomViewModel> _logger;
    private readonly IKeyboardShortcutService _shortcuts;
    private readonly TimeProvider _time;
    private IDispatcher? _dispatcher;

    private SynchronizationContext? _uiContext;
    private IDispatcherTimer? _timer;
    private CancellationTokenSource? _pollCts;
    private CancellationTokenSource? _wakeCts;
    private Task _pollTask = Task.CompletedTask;
    private Task _backgroundTask = Task.CompletedTask;
    private int _consecutiveFailures;
    private TimeSpan? _retryAfter;
    private bool _isVisible;
    private bool _isForeground = true;
    private bool _attempted;
    private bool _closing;
    private bool _closeNotified;
    private bool _completionRefreshRequested;
    private Guid _roomId;
    private RoomState? _room;
    private RoomPhaseKind? _announcedPhase;
    private RoomFinishSummary? _summary;
    private RoomFinishSummary? _notFoundSummary;
    private bool _endedWithoutSummary;
    private string? _summaryGoalTitle;
    private bool _requiresSignIn;
    private string _signInMessage = RoomMessages.NotSignedInMessage;
    private string _phaseText = string.Empty;
    private string _phaseIcon = string.Empty;
    private string _countdownText = string.Empty;
    private string _countdownDescription = string.Empty;
    private string _totalRemainingText = string.Empty;
    private string _myStudiedText = string.Empty;
    private double _phaseProgress;
    private string _nextBreakText = string.Empty;
    private int _planDone;
    private int _planCurrentIndex = -1;
    private string? _goalTitleId;
    private string? _goalTitle;
    private string? _codeNotice;
    private string? _codeError;

    /// <param name="dispatcher">Para el temporizador de la cuenta atrás; sin él, el del hilo de la UI al aparecer.</param>
    /// <param name="time">Reloj de las esperas entre consultas y zona de las fechas; por defecto, el del sistema.</param>
    public RoomViewModel(IRoomsService rooms, DBManager db, IDialogService dialogs, INavigationService navigation, IShare share,
        IClipboard clipboard, IAccessibilityAnnouncer announcer, ILogger<RoomViewModel> logger, IKeyboardShortcutService shortcuts,
        IDispatcher? dispatcher = null, TimeProvider? time = null)
    {
        _rooms = rooms;
        _db = db;
        _dialogs = dialogs;
        _navigation = navigation;
        _share = share;
        _clipboard = clipboard;
        _announcer = announcer;
        _logger = logger;
        _shortcuts = shortcuts;
        _dispatcher = dispatcher;
        _time = time ?? TimeProvider.System;
        // Sin conexión con la sala (§12) los controles del organizador se deshabilitan y la página lo dice; salir sigue
        // disponible («Salir igualmente»).
        StartCommand = new AsyncRelayCommand(StartAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsConnectionLost && CanStart);
        PauseCommand = new AsyncRelayCommand(PauseAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsConnectionLost && ShowPause);
        ResumeCommand = new AsyncRelayCommand(ResumeAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsConnectionLost && ShowResume);
        EndCommand = new AsyncRelayCommand(EndAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsConnectionLost && ShowEnd);
        LeaveCommand = new AsyncRelayCommand(LeaveAsync, OnUnexpectedErrorAsync, () => !IsBusy && ShowLeave);
        RegenerateCodeCommand = new AsyncRelayCommand(RegenerateCodeAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsConnectionLost && ShowCode);
        CopyCodeCommand = new AsyncRelayCommand(CopyCodeAsync, OnUnexpectedErrorAsync, () => HasCode);
        ShareCodeCommand = new AsyncRelayCommand(ShareCodeAsync, OnUnexpectedErrorAsync, () => HasCode);
        RemoveParticipantCommand = new AsyncRelayCommand<RoomParticipantEntry>(RemoveParticipantAsync, OnUnexpectedErrorAsync);
        RetryCommand = new AsyncRelayCommand(RetryAsync, OnUnexpectedErrorAsync);
        BackCommand = new AsyncRelayCommand(GoBackAsync, OnUnexpectedErrorAsync);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnUnexpectedErrorAsync);
    }

    /// <summary>Parámetros de navegación para abrir la sala <paramref name="roomId"/>.</summary>
    public static Dictionary<string, object> BuildParameters(Guid roomId) => new() { [RoomIdParameter] = roomId };

    public Guid RoomId => _roomId;

    /// <summary>Último estado aplicado (del servicio), o null.</summary>
    public RoomState? Room => _room;

    // ===================== Estados de pantalla =====================

    /// <summary>Hay sala que mostrar (ni resumen, ni cierre, ni falta de sesión).</summary>
    public bool HasRoom => _room is not null && !ShowSummary && !RequiresSignIn && !_closing;

    /// <summary>Primera carga sin copia anterior.</summary>
    public bool ShowLoading => _room is null && !_attempted && !ShowSummary && !RequiresSignIn && !_closing;

    /// <summary>No se ha podido cargar y no hay copia anterior.</summary>
    public bool ShowUnknown => _room is null && _attempted && !ShowSummary && !RequiresSignIn && !_closing;

    /// <summary>Estado sacado de la copia local, antes de la primera respuesta del servidor.</summary>
    public bool IsFromCache => HasRoom && _room!.IsFromCache;

    /// <summary>La última consulta falló por red o servidor: «Sin conexión con la sala: tu estudio sigue contando».</summary>
    public bool IsConnectionLost => HasRoom && _rooms.IsConnectionLost;

    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) NotifyRoom(); }
    }

    public string SignInMessage
    {
        get => _signInMessage;
        private set => SetProperty(ref _signInMessage, value);
    }

    /// <summary>Hay cuenta pero la sesión caducó: la bienvenida de Juntos pide volver a entrar en vez de crear una cuenta.</summary>
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == RoomMessages.SessionExpiredMessage;

    // ===================== Fase y tiempos =====================

    public bool IsOrganizer => HasRoom && _room!.IsOrganizer;
    public bool IsLobby => HasRoom && _room!.Status == RoomStatus.Lobby;
    public bool IsRunning => HasRoom && _room!.Status == RoomStatus.Running;
    public bool IsPaused => HasRoom && _room!.Status == RoomStatus.Paused;

    /// <summary>«Estudio · bloque 2 de 4», «Descanso», «En espera», «En pausa · bloque 2 de 4».</summary>
    public string PhaseText { get => _phaseText; private set => SetProperty(ref _phaseText, value); }

    public string PhaseIcon { get => _phaseIcon; private set => SetProperty(ref _phaseIcon, value); }

    /// <summary>Cuenta atrás grande de la fase («12:05»); en espera, la duración del primer bloque.</summary>
    public string CountdownText { get => _countdownText; private set => SetProperty(ref _countdownText, value); }

    /// <summary>
    /// «Estudio, quedan 12 minutos» para lectores de pantalla. Solo cambia con los minutos, así que no se anuncia cada segundo.
    /// </summary>
    public string CountdownDescription { get => _countdownDescription; private set => SetProperty(ref _countdownDescription, value); }

    /// <summary>«Quedan 1 h 35 min en total» o, en espera, «Duración total: 1 h 55 min».</summary>
    public string TotalRemainingText { get => _totalRemainingText; private set => SetProperty(ref _totalRemainingText, value); }

    /// <summary>«Has estudiado 23 min en esta sala» (solo si se sigue en este dispositivo).</summary>
    public string MyStudiedText
    {
        get => _myStudiedText;
        private set { if (SetProperty(ref _myStudiedText, value)) OnPropertyChanged(nameof(HasMyStudiedText)); }
    }

    public bool HasMyStudiedText => HasRoom && MyStudiedText.Length > 0;

    /// <summary>«4 bloques de 25 min con descansos de 5 min».</summary>
    public string PlanText => HasRoom ? RoomMessages.PlanText(_room!.Plan) : string.Empty;

    /// <summary>Parte transcurrida de la fase actual (anillo de la cuenta atrás): 0 en espera y 1 al terminar.</summary>
    public double PhaseProgress { get => _phaseProgress; private set => SetProperty(ref _phaseProgress, value); }

    /// <summary>«Próximo descanso a las 18:25» en estudio con la sala en marcha y otro bloque detrás; si no, vacío.</summary>
    public string NextBreakText
    {
        get => _nextBreakText;
        private set { if (SetProperty(ref _nextBreakText, value)) OnPropertyChanged(nameof(HasNextBreak)); }
    }

    public bool HasNextBreak => HasRoom && NextBreakText.Length > 0;

    /// <summary>Segmentos del plan de bloques (§10): uno por bloque.</summary>
    public int PlanBlocks => HasRoom ? _room!.Plan.Blocks : 0;

    /// <summary>Bloques de estudio ya terminados.</summary>
    public int PlanDone { get => _planDone; private set => SetProperty(ref _planDone, value); }

    /// <summary>Bloque de estudio en curso (contorno Accent) o −1.</summary>
    public int PlanCurrentIndex { get => _planCurrentIndex; private set => SetProperty(ref _planCurrentIndex, value); }

    /// <summary>
    /// Bloques hechos y bloque actual del plan: en estudio del bloque b, b−1 hechos y el b actual; en el descanso que lo
    /// sigue, b hechos y ninguno actual; en espera, ninguno; terminado o cumplido el plan, todos.
    /// </summary>
    public static (int Done, int Current) PlanSegments(RoomStatus status, RoomPhase phase, int blocks) => status switch
    {
        RoomStatus.Lobby => (0, -1),
        RoomStatus.Ended => (blocks, -1),
        _ => phase.Kind switch
        {
            RoomPhaseKind.Study => (Math.Clamp(phase.Block - 1, 0, blocks), Math.Clamp(phase.Block - 1, 0, blocks - 1)),
            RoomPhaseKind.Break => (Math.Clamp(phase.Block, 0, blocks), -1),
            _ => (phase.IsPlanCompleted ? blocks : 0, -1)
        }
    };

    // ===================== Código (organizador) =====================

    /// <summary>Tarjeta del código: organizador y sala sin terminar.</summary>
    public bool ShowCode => IsOrganizer && !_room!.IsEnded;

    /// <summary>Se conoce el código en claro (tras crear la sala o regenerarlo en esta ejecución).</summary>
    public bool HasCode => ShowCode && !string.IsNullOrEmpty(_room!.Code);

    public bool ShowCodeUnknown => ShowCode && !HasCode;

    /// <summary>«ABCD-EFGH».</summary>
    public string CodeText => HasCode ? FriendRules.FormatInvitationCode(_room!.Code!) : string.Empty;

    /// <summary>«Código de la sala: A B C D, E F G H».</summary>
    public string CodeDescription => HasCode
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_CodeDescription,
            string.Join(", ", CodeText.Split('-').Select(part => string.Join(' ', part.ToCharArray()))))
        : string.Empty;

    /// <summary>«Caduca el viernes 28 de noviembre a las 18:30» (hora local).</summary>
    public string CodeExpiryText => ShowCode && _room!.CodeExpiresAtUtc != default
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_CodeExpiry,
            RoomMessages.FormatLocal(_room.CodeExpiresAtUtc, _time.LocalTimeZone))
        : string.Empty;

    public bool HasCodeExpiry => CodeExpiryText.Length > 0;

    public string? CodeNotice
    {
        get => _codeNotice;
        private set { if (SetProperty(ref _codeNotice, value)) OnPropertyChanged(nameof(HasCodeNotice)); }
    }

    public bool HasCodeNotice => !string.IsNullOrEmpty(CodeNotice);

    public string? CodeError
    {
        get => _codeError;
        private set { if (SetProperty(ref _codeError, value)) OnPropertyChanged(nameof(HasCodeError)); }
    }

    public bool HasCodeError => !string.IsNullOrEmpty(CodeError);

    // ===================== Participantes =====================

    /// <summary>Participantes dentro (organizador primero, como los envía el servidor).</summary>
    public ObservableCollection<RoomParticipantEntry> Participants { get; } = [];

    /// <summary>«Participantes (3 de 6)».</summary>
    public string ParticipantsTitle =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Room_ParticipantsTitle, Participants.Count, RoomLimits.MaxParticipants);

    /// <summary>Copia local tras reiniciar la app: la sala aún no trae participantes.</summary>
    public bool ShowParticipantsLoading => HasRoom && Participants.Count == 0;

    /// <summary>«Expulsar» habilitado: sin otra acción en curso y con conexión con la sala.</summary>
    public bool CanRemoveParticipants => !IsBusy && !IsConnectionLost;

    // ===================== Acciones disponibles =====================

    public bool ShowStart => IsOrganizer && _room!.Status == RoomStatus.Lobby;
    public bool CanStart => ShowStart && _room!.CanStart;
    /// <summary>En espera sin gente suficiente: se explica por qué no se puede iniciar.</summary>
    public bool ShowStartHint => ShowStart && !_room!.CanStart && !_room.IsFromCache;
    public string StartHintText => RoomMessages.NotEnoughParticipantsMessage;
    public bool ShowPause => IsOrganizer && _room!.Status == RoomStatus.Running;
    public bool ShowResume => IsOrganizer && _room!.Status == RoomStatus.Paused;
    public bool ShowEnd => IsOrganizer && !_room!.IsEnded;
    public bool ShowLeave => HasRoom && !_room!.IsEnded;
    public string LeaveHint => IsOrganizer
        ? AppResources.Room_LeaveHintOrganizer
        : AppResources.Room_LeaveHint;

    // ===================== Resumen =====================

    public bool ShowSummary => _summary is not null || _endedWithoutSummary;

    /// <summary>«Sala terminada · has estudiado 45 min en “Repasar async”».</summary>
    public string SummaryText => _summary is { } s
        ? RoomMessages.SummaryText(s.StudiedMinutes, _summaryGoalTitle)
        : _endedWithoutSummary ? RoomMessages.EndedPhaseText : string.Empty;

    public string SummaryReasonText => _summary is { } s
        ? RoomMessages.FinishReasonText(s.Reason, s.EndReason)
        : _endedWithoutSummary ? RoomMessages.EndReasonText(_room?.EndReason) : string.Empty;

    public string SummarySavedText => _summary is { } s ? RoomMessages.SavedText(s) : string.Empty;
    public bool HasSummarySavedText => SummarySavedText.Length > 0;

    /// <summary>Resumen mostrado (para tests).</summary>
    public RoomFinishSummary? Summary => _summary;

    // ===================== Comandos =====================

    public AsyncRelayCommand StartCommand { get; }
    public AsyncRelayCommand PauseCommand { get; }
    public AsyncRelayCommand ResumeCommand { get; }
    /// <summary>Confirma y termina la sala para todos (organizador).</summary>
    public AsyncRelayCommand EndCommand { get; }
    /// <summary>Confirma (avisando al organizador de que termina para todos) y sale.</summary>
    public AsyncRelayCommand LeaveCommand { get; }
    /// <summary>Confirma y regenera el código (organizador).</summary>
    public AsyncRelayCommand RegenerateCodeCommand { get; }
    public AsyncRelayCommand CopyCodeCommand { get; }
    public AsyncRelayCommand ShareCodeCommand { get; }
    /// <summary>Confirma y expulsa a un participante (organizador).</summary>
    public AsyncRelayCommand<RoomParticipantEntry> RemoveParticipantCommand { get; }
    /// <summary>Vuelve a consultar la sala al momento.</summary>
    public AsyncRelayCommand RetryCommand { get; }
    /// <summary>«Volver» desde el resumen.</summary>
    public AsyncRelayCommand BackCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }

    // ===================== Ciclo de vida =====================

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue(RoomIdParameter, out var value)) return;
        var id = value switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, out var parsed) => parsed,
            _ => Guid.Empty
        };
        if (id == _roomId) return;
        StopPolling();
        _roomId = id;
        _room = null;
        _summary = null;
        _notFoundSummary = null;
        _endedWithoutSummary = false;
        _summaryGoalTitle = null;
        _attempted = false;
        _closing = false;
        _closeNotified = false;
        _announcedPhase = null;
        _goalTitleId = null;
        _goalTitle = null;
        _consecutiveFailures = 0;
        _retryAfter = null;
        Participants.Clear();
        NotifyRoom();
    }

    /// <summary>
    /// Al aparecer: escucha la sala, muestra la última copia, arranca la cuenta atrás y consulta al servidor; después sigue
    /// consultando cada <see cref="PollInterval"/>. Termina tras la primera consulta.
    /// </summary>
    public async Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _isForeground = true;
        _rooms.StateChanged -= OnRoomsStateChanged;
        _rooms.StateChanged += OnRoomsStateChanged;
        // Espacio pausa o reanuda (solo el organizador) mientras la página está visible.
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        _shortcuts.ShortcutInvoked += OnShortcutInvoked;
        if (_closing || _roomId == Guid.Empty)
        {
            // El cierre (404) pudo llegar con la página oculta: se avisa y se vuelve atrás ahora.
            await CloseAsNotFoundAsync(_notFoundSummary);
            return;
        }
        if (ShowSummary || RequiresSignIn) return;
        if (_rooms.LastFinished is { } finished && finished.RoomId == _roomId && !_rooms.HasActiveRoom)
        {
            await ShowSummaryAsync(finished);
            return;
        }
        if (_rooms.Current is { } current && current.Id == _roomId) Apply(current);
        await EnsureGoalTitleAsync();
        StartTimer();
        await StartPollingAsync();
    }

    /// <summary>Al salir: deja de escuchar, para la cuenta atrás y las consultas. Una acción en curso no se cancela.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _rooms.StateChanged -= OnRoomsStateChanged;
        _shortcuts.ShortcutInvoked -= OnShortcutInvoked;
        StopTimer();
        StopPolling();
    }

    private void OnShortcutInvoked(object? sender, KeyboardShortcutEventArgs e)
    {
        if (e.Shortcut != KeyboardShortcut.TogglePause) return;
        var command = PauseCommand.CanExecute(null) ? PauseCommand : ResumeCommand.CanExecute(null) ? ResumeCommand : null;
        if (command is null) return;
        e.Handled = true;
        command.Execute(null);
    }

    /// <summary>La app pasa a segundo plano con la página abierta: deja de consultar (el estudio sigue contando en local).</summary>
    public void EnterBackground()
    {
        _isForeground = false;
        StopTimer();
        StopPolling();
    }

    /// <summary>La app vuelve a primer plano con la página abierta: consulta al instante y reanuda la cuenta atrás.</summary>
    public Task ReturnToForegroundAsync()
    {
        _isForeground = true;
        if (!_isVisible || ShowSummary || RequiresSignIn || _closing) return Task.CompletedTask;
        Tick();
        StartTimer();
        return StartPollingAsync();
    }

    /// <summary>Hay consultas periódicas en marcha (para tests).</summary>
    internal bool IsPolling => _pollCts is not null;

    /// <summary>La cuenta atrás está en marcha (para tests).</summary>
    internal bool IsTimerRunning => _timer is not null;

    /// <summary>Espera hasta la siguiente consulta según los fallos de red seguidos: 5 s, 10 s y 20 s como máximo.</summary>
    internal TimeSpan CurrentPollDelay
    {
        get
        {
            var delay = _consecutiveFailures switch
            {
                0 => PollInterval,
                1 => FirstBackoff,
                _ => MaxBackoff
            };
            if (_retryAfter is { } retry && retry > delay) delay = retry < MaxRetryAfter ? retry : MaxRetryAfter;
            return delay;
        }
    }

    /// <summary>Fallos de red o servidor seguidos en las consultas (para tests).</summary>
    internal int ConsecutiveFailures => _consecutiveFailures;

    /// <summary>Espera a que terminen las consultas periódicas (para tests).</summary>
    internal Task WhenPollingStoppedAsync() => _pollTask;

    /// <summary>Espera a que termine lo lanzado por el último <see cref="IRoomsService.StateChanged"/> (para tests).</summary>
    internal Task WhenBackgroundHandledAsync() => _backgroundTask;

    // ===================== Consultas periódicas =====================

    private async Task StartPollingAsync()
    {
        if (!_isVisible || !_isForeground || ShowSummary || RequiresSignIn || _closing) return;
        if (_pollCts is not null)
        {
            WakePolling();
            return;
        }
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        var keepPolling = false;
        try
        {
            keepPolling = await PollOnceAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Consulta de la sala cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado al consultar la sala.");
            keepPolling = true;
        }
        if (keepPolling && !cts.IsCancellationRequested && ReferenceEquals(_pollCts, cts))
        {
            _pollTask = PollLoopAsync(cts);
            return;
        }
        ReleasePolling(cts);
    }

    /// <summary>Bucle de consultas. Es dueño de <paramref name="cts"/> y lo libera al terminar.</summary>
    private async Task PollLoopAsync(CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await WaitAsync(CurrentPollDelay, token);
                if (token.IsCancellationRequested) break;
                bool keepPolling;
                try
                {
                    keepPolling = await PollOnceAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error inesperado al consultar la sala.");
                    keepPolling = true;
                }
                if (!keepPolling) break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _logger.LogDebug("Consultas de la sala detenidas.");
        }
        finally
        {
            ReleasePolling(cts);
        }
    }

    /// <summary>Espera <paramref name="delay"/> o hasta que <see cref="WakePolling"/> la corte (vuelta a primer plano, reintento…).</summary>
    private async Task WaitAsync(TimeSpan delay, CancellationToken token)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
        _wakeCts = wake;
        try
        {
            await Task.Delay(delay, _time, wake.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            _logger.LogDebug("Espera entre consultas de la sala interrumpida para consultar al momento.");
        }
        finally
        {
            if (ReferenceEquals(_wakeCts, wake)) _wakeCts = null;
        }
    }

    private void WakePolling()
    {
        var wake = _wakeCts;
        if (wake is null) return;
        try
        {
            wake.Cancel();
        }
        catch (ObjectDisposedException)
        {
            _logger.LogDebug("La espera entre consultas ya había terminado.");
        }
    }

    private void StopPolling()
    {
        var cts = _pollCts;
        if (cts is null) return;
        // Quien la creó la libera al terminar; aquí solo se cancela y se olvida para poder arrancar otra.
        _pollCts = null;
        _wakeCts = null;
        cts.Cancel();
    }

    private void ReleasePolling(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_pollCts, cts)) _pollCts = null;
        cts.Dispose();
    }

    /// <summary>Una consulta (latido + estado). false si ya no hay que seguir consultando.</summary>
    private async Task<bool> PollOnceAsync(CancellationToken token)
    {
        var result = await _rooms.RefreshAsync(_roomId, token);
        if (token.IsCancellationRequested) return false;
        return await HandleResultAsync(result, failureTitle: null);
    }

    // ===================== Resultados =====================

    /// <summary>
    /// Aplica un resultado de consulta o de acción. Con <paramref name="failureTitle"/> (acciones) los fallos se muestran en
    /// una alerta; sin él (consultas), los de red cuentan para la espera creciente. false si la sala ya no se muestra.
    /// </summary>
    private async Task<bool> HandleResultAsync(RoomsResult<RoomState> result, string? failureTitle, string? connectivitySuffix = null)
    {
        MarkAttempted();
        if (result.Status is RoomsResultStatus.NotFound or RoomsResultStatus.Removed)
        {
            await CloseAsNotFoundAsync(result.Finished);
            return false;
        }
        if (result.Finished is { } finished)
        {
            await ShowSummaryAsync(finished);
            return false;
        }
        switch (result.Status)
        {
            case RoomsResultStatus.Success:
            case RoomsResultStatus.LocalStorageFailed:
                ResetBackoff();
                if (result.Value is { } room) Apply(room);
                await EnsureGoalTitleAsync();
                ErrorMessage = result.Status == RoomsResultStatus.LocalStorageFailed ? RoomMessages.LocalStorageFailedMessage : null;
                if (_room is { IsEnded: true })
                {
                    ShowEndedWithoutSummary();
                    return false;
                }
                return true;
            case RoomsResultStatus.NotSignedIn:
                ShowSignInRequired(RoomMessages.NotSignedInMessage);
                return false;
            case RoomsResultStatus.SessionExpired:
                ShowSignInRequired(RoomMessages.SessionExpiredMessage);
                return false;
        }

        var message = RoomMessages.DescribeFailure(result);
        if (failureTitle is null)
        {
            if (RoomMessages.IsConnectivityFailure(result.Status))
            {
                _consecutiveFailures++;
                _retryAfter = result.RetryAfter;
            }
            // Con sala mostrada basta el aviso «Sin conexión con la sala»; sin ella se explica el fallo.
            ErrorMessage = _room is null ? message : null;
            NotifyConnection();
            return true;
        }

        if (RoomMessages.IsConnectivityFailure(result.Status) && connectivitySuffix is not null) message += connectivitySuffix;
        NotifyConnection();
        await _dialogs.ShowAlertAsync(failureTitle, message);
        // El estado cambió en el servidor (otra persona, otro dispositivo…): se trae el actual al momento.
        if (result.Status is RoomsResultStatus.InvalidState or RoomsResultStatus.Forbidden or RoomsResultStatus.NotEnoughParticipants)
            WakePolling();
        return true;
    }

    private void ResetBackoff()
    {
        _consecutiveFailures = 0;
        _retryAfter = null;
    }

    private void Apply(RoomState room)
    {
        if (room.Id != _roomId) return;
        _room = room;
        if (room.Status != RoomStatus.Running) _completionRefreshRequested = false;
        ReplaceParticipants(room);
        NotifyRoom();
        Tick();
    }

    /// <summary>Sustituye la lista solo si cambia (orden del servidor).</summary>
    private void ReplaceParticipants(RoomState room)
    {
        // La copia local no trae participantes: se conservan los últimos conocidos hasta la respuesta del servidor.
        if (room.IsFromCache && room.Participants.Count == 0 && Participants.Count > 0) return;
        var canRemove = room.IsOrganizer && !room.IsEnded;
        var entries = room.Participants.Select(p => new RoomParticipantEntry(p, canRemove)).ToList();
        if (entries.Count == Participants.Count && entries.Zip(Participants).All(pair => pair.First.HasSameContent(pair.Second))) return;
        Participants.Clear();
        foreach (var entry in entries) Participants.Add(entry);
        OnPropertyChanged(nameof(ParticipantsTitle));
        OnPropertyChanged(nameof(ShowParticipantsLoading));
    }

    /// <summary>Repinta la cuenta atrás con la fase calculada por el servicio (sin red). Lo llama el temporizador cada segundo.</summary>
    internal void Tick()
    {
        if (_room is not { } room || ShowSummary || _closing) return;
        var phase = _rooms.Current?.Id == _roomId ? _rooms.CurrentPhase : LocalPhase(room);
        PhaseText = RoomMessages.PhaseText(room.Status, phase, room.Plan.Blocks);
        PhaseIcon = RoomMessages.PhaseIcon(room.Status, phase);
        switch (room.Status)
        {
            case RoomStatus.Lobby:
                CountdownText = RoomMessages.FormatCountdown(room.Plan.Study);
                CountdownDescription = string.Format(CultureInfo.CurrentCulture, AppResources.Room_LobbyCountdownDescription,
                    RoomMessages.LobbyPhaseText);
                TotalRemainingText = string.Format(CultureInfo.CurrentCulture, AppResources.Room_TotalDuration,
                    RoomMessages.FormatMinutes(room.Plan.TotalMinutes));
                break;
            case RoomStatus.Ended:
                CountdownText = RoomMessages.FormatCountdown(TimeSpan.Zero);
                CountdownDescription = RoomMessages.EndedPhaseText;
                TotalRemainingText = string.Empty;
                break;
            default:
                CountdownText = RoomMessages.FormatCountdown(phase.Remaining);
                CountdownDescription = phase.Kind == RoomPhaseKind.None
                    ? RoomMessages.SpokenPhase(room.Status, phase)
                    : string.Format(CultureInfo.CurrentCulture, AppResources.Room_CountdownDescription,
                        RoomMessages.SpokenPhase(room.Status, phase), RoomMessages.SpokenRemaining(phase.Remaining));
                TotalRemainingText = phase.TotalRemaining > TimeSpan.Zero
                    ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_TotalRemaining,
                        RoomMessages.FormatMinutes(RoomMessages.SpokenMinutes(phase.TotalRemaining)))
                    : string.Empty;
                break;
        }
        var (done, current) = PlanSegments(room.Status, phase, room.Plan.Blocks);
        PlanDone = done;
        PlanCurrentIndex = current;
        PhaseProgress = PhaseFraction(room, phase);
        NextBreakText = room.Status == RoomStatus.Running && phase.Kind == RoomPhaseKind.Study && phase.Block < room.Plan.Blocks
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_NextBreak,
                TimeZoneInfo.ConvertTime(_time.GetUtcNow() + phase.Remaining, _time.LocalTimeZone).ToString("t", CultureInfo.CurrentCulture))
            : string.Empty;
        var studied = _rooms.HasActiveRoom && room.GoalId is not null ? _rooms.MyStudiedTime : (TimeSpan?)null;
        MyStudiedText = studied is not { } time ? string.Empty
            : _goalTitleId == room.GoalId && !string.IsNullOrWhiteSpace(_goalTitle)
                ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_MyStudiedInGoal, (int)time.TotalMinutes, _goalTitle.Trim())
                : string.Format(CultureInfo.CurrentCulture, AppResources.Room_MyStudied, (int)time.TotalMinutes);
        OnPropertyChanged(nameof(HasMyStudiedText));
        AnnouncePhaseChange(room.Status, phase);
        // El plan se ha cumplido entre consultas: se pide el estado final al momento (el servidor la cierra en ese instante).
        if (room.Status == RoomStatus.Running && phase.IsPlanCompleted && !_completionRefreshRequested)
        {
            _completionRefreshRequested = true;
            WakePolling();
        }
    }

    /// <summary>Parte transcurrida de la fase (anillo): estudio sobre su duración, descanso sobre la suya.</summary>
    private static double PhaseFraction(RoomState room, RoomPhase phase)
    {
        if (room.Status == RoomStatus.Ended || phase.IsPlanCompleted) return 1d;
        var length = phase.Kind switch
        {
            RoomPhaseKind.Study => room.Plan.Study,
            RoomPhaseKind.Break => room.Plan.Break,
            _ => TimeSpan.Zero
        };
        return length > TimeSpan.Zero ? Math.Clamp(1d - phase.Remaining / length, 0d, 1d) : 0d;
    }

    /// <summary>Lee una vez el título del objetivo de la sala para «Llevas 34 min en …» (sin red).</summary>
    private async Task EnsureGoalTitleAsync()
    {
        var goalId = _room?.GoalId;
        if (goalId is null || goalId == _goalTitleId) return;
        _goalTitleId = goalId;
        _goalTitle = await GetGoalTitleAsync(goalId);
        Tick();
    }

    /// <summary>Fase de una sala que el servicio ya no muestra como actual, con la hora del servidor estimada.</summary>
    private RoomPhase LocalPhase(RoomState room) => room.Status is RoomStatus.Running or RoomStatus.Paused
        ? room.Plan.GetPhase(room.Runs, (_time.GetUtcNow() + _rooms.ClockOffset).UtcDateTime)
        : RoomPhase.None(TimeSpan.Zero, room.Plan.Total);

    /// <summary>Anuncia el cambio de estudio a descanso (y al revés) una sola vez; nunca la cuenta atrás.</summary>
    private void AnnouncePhaseChange(RoomStatus status, RoomPhase phase)
    {
        var kind = status == RoomStatus.Running ? phase.Kind : (RoomPhaseKind?)null;
        if (kind == _announcedPhase) return;
        var previous = _announcedPhase;
        _announcedPhase = kind;
        if (previous is null || kind is null or RoomPhaseKind.None) return;
        _announcer.Announce(PhaseText);
    }

    // ===================== Cierre =====================

    private async Task ShowSummaryAsync(RoomFinishSummary finished)
    {
        if (_summary is not null) return;
        _summary = finished;
        StopForClose();
        _rooms.ClearLastFinished();
        NotifyRoom();
        _summaryGoalTitle = await GetGoalTitleAsync(finished.GoalId);
        OnPropertyChanged(nameof(SummaryText));
        if (_isVisible) _announcer.Announce(string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_FinishedNotice, SummaryText, SummaryReasonText));
    }

    private void ShowEndedWithoutSummary()
    {
        if (ShowSummary) return;
        _endedWithoutSummary = true;
        StopForClose();
        NotifyRoom();
        if (_isVisible) _announcer.Announce(string.Format(CultureInfo.CurrentCulture, AppResources.Rooms_FinishedNotice, SummaryText, SummaryReasonText));
    }

    /// <summary>«Sala no disponible / Esta sala ya no está disponible» (con lo estudiado si se guardó) y vuelta atrás.</summary>
    private async Task CloseAsNotFoundAsync(RoomFinishSummary? finished)
    {
        _closing = true;
        _notFoundSummary ??= finished;
        StopForClose();
        NotifyRoom();
        // Una sola alerta aunque el 404 llegue a la vez por el evento del servicio y por la respuesta.
        if (!_isVisible || _closeNotified) return;
        _closeNotified = true;
        var message = RoomMessages.NotFoundMessage;
        if (_notFoundSummary is { } summary)
        {
            _rooms.ClearLastFinished();
            var title = await GetGoalTitleAsync(summary.GoalId);
            if (summary.Session is not null)
            {
                message += string.IsNullOrWhiteSpace(title)
                    ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_NotFoundStudiedSaved, summary.StudiedMinutes)
                    : string.Format(CultureInfo.CurrentCulture, AppResources.Room_NotFoundStudiedSavedWithGoal,
                        summary.StudiedMinutes, title.Trim());
            }
        }
        await _dialogs.ShowAlertAsync(RoomMessages.NotFoundTitle, message);
        await GoBackAsync();
    }

    private void ShowSignInRequired(string message)
    {
        StopForClose();
        SignInMessage = message;
        RequiresSignIn = true;
    }

    /// <summary>Deja de consultar y de repintar, y vacía la lista (la sala ya no se muestra).</summary>
    private void StopForClose()
    {
        StopPolling();
        StopTimer();
        Participants.Clear();
        OnPropertyChanged(nameof(ParticipantsTitle));
        OnPropertyChanged(nameof(ShowParticipantsLoading));
    }

    private async Task GoBackAsync()
    {
        if (!_isVisible) return;
        try
        {
            await _navigation.GoToAsync("..");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo volver atrás desde la sala.");
            ErrorMessage = AppResources.Room_GoBackFailed;
        }
    }

    private async Task<string?> GetGoalTitleAsync(string? goalId)
    {
        if (string.IsNullOrWhiteSpace(goalId)) return null;
        try
        {
            return (await _db.GetGoalAsync(goalId))?.Title;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer el objetivo de la sala.");
            return null;
        }
    }

    // ===================== Eventos del servicio =====================

    private void OnRoomsStateChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleRoomsStateChanged();
        else context.Post(static state => ((RoomViewModel)state!).HandleRoomsStateChanged(), this);
    }

    private void HandleRoomsStateChanged()
    {
        if (!_isVisible || ShowSummary || _closing || RequiresSignIn) return;
        if (!_rooms.HasActiveRoom && _room?.GoalId is not null && _rooms.LastFinished is { } finished && finished.RoomId == _roomId)
        {
            // La participación se cerró fuera de esta página (cambio de cuenta, recuperación al volver a primer plano…).
            _backgroundTask = finished.Reason == RoomFinishReason.NotAvailable
                ? CloseAsNotFoundAsync(finished)
                : ShowSummaryAsync(finished);
            return;
        }
        if (_rooms.Current is { } current && current.Id == _roomId && !ReferenceEquals(current, _room)) Apply(current);
        else NotifyConnection();
    }

    // ===================== Acciones =====================

    private Task StartAsync() =>
        CanStart ? RunActionAsync(token => _rooms.StartAsync(_roomId, token), StartFailedTitle, StartedAnnouncement) : Task.CompletedTask;

    private Task PauseAsync() =>
        ShowPause ? RunActionAsync(token => _rooms.PauseAsync(_roomId, token), PauseFailedTitle, PausedAnnouncement) : Task.CompletedTask;

    private Task ResumeAsync() =>
        ShowResume ? RunActionAsync(token => _rooms.ResumeAsync(_roomId, token), ResumeFailedTitle, ResumedAnnouncement) : Task.CompletedTask;

    private async Task EndAsync()
    {
        if (IsBusy || !ShowEnd) return;
        if (!await _dialogs.ConfirmAsync(EndTitle, EndMessage, EndAction, StayText) || !ShowEnd) return;
        await RunActionAsync(token => _rooms.EndAsync(_roomId, token), EndFailedTitle, null);
    }

    private async Task LeaveAsync()
    {
        if (IsBusy || !ShowLeave) return;
        var organizer = IsOrganizer;
        var confirmed = organizer
            ? await _dialogs.ConfirmAsync(LeaveAsOrganizerTitle, LeaveAsOrganizerMessage, LeaveAsOrganizerAction, StayText)
            : await _dialogs.ConfirmAsync(LeaveTitle, LeaveMessage, LeaveAction, StayText);
        if (!confirmed || !ShowLeave || IsBusy) return;

        RoomsResult<RoomState> result;
        SetBusy(true);
        try
        {
            result = await _rooms.LeaveAsync(_roomId, CancellationToken.None);
            // Sin conexión con la sala seguida aquí se ofrece «Salir igualmente»; el resto, como cualquier acción.
            var offerLocal = RoomMessages.IsConnectivityFailure(result.Status) && result.Finished is null &&
                             _rooms.HasActiveRoom && _room?.GoalId is not null;
            if (!offerLocal)
            {
                await HandleResultAsync(result, LeaveFailedTitle, StillCountingSuffix);
                return;
            }
            NotifyConnection();
        }
        finally
        {
            SetBusy(false);
        }
        await OfferLeaveLocallyAsync();
    }

    /// <summary>«Salir igualmente»: cierra la participación aquí y la salida se envía a la sala cuando vuelva la conexión.</summary>
    private async Task OfferLeaveLocallyAsync()
    {
        if (!await _dialogs.ConfirmAsync(RoomMessages.LeaveOfflineTitle, RoomMessages.LeaveOfflineMessage,
                RoomMessages.LeaveAnywayAction, StayText) || IsBusy || !ShowLeave)
            return;
        SetBusy(true);
        try
        {
            var result = await _rooms.LeaveLocallyAsync(_roomId, CancellationToken.None);
            if (result.Finished is { } finished)
            {
                await ShowSummaryAsync(finished);
                return;
            }
            if (!result.IsSuccess) await _dialogs.ShowAlertAsync(LeaveFailedTitle, RoomMessages.DescribeFailure(result));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RegenerateCodeAsync()
    {
        if (IsBusy || !ShowCode) return;
        if (!await _dialogs.ConfirmAsync(RegenerateTitle, RegenerateMessage, RegenerateAction, CancelText) || !ShowCode) return;
        CodeNotice = null;
        CodeError = null;
        var regenerated = await RunActionAsync(token => _rooms.RegenerateCodeAsync(_roomId, token), RegenerateFailedTitle, RegeneratedNotice);
        if (regenerated) CodeNotice = RegeneratedNotice;
    }

    private async Task RemoveParticipantAsync(RoomParticipantEntry? entry)
    {
        if (entry is not { CanRemove: true } || IsBusy || IsConnectionLost || !IsOrganizer) return;
        var title = string.Format(CultureInfo.CurrentCulture, AppResources.Room_RemoveTitle, entry.DisplayName);
        var message = string.Format(CultureInfo.CurrentCulture, AppResources.Room_RemoveMessage, entry.DisplayName);
        if (!await _dialogs.ConfirmAsync(title, message, RemoveAction, CancelText) || !IsOrganizer) return;
        await RunActionAsync(token => _rooms.RemoveParticipantAsync(_roomId, entry.AccountId, token), RemoveFailedTitle,
            RemovedAnnouncement);
    }

    /// <summary>Acción sobre la sala. No se cancela al salir de la página (el servidor puede haberla hecho). true si tuvo éxito.</summary>
    private async Task<bool> RunActionAsync(Func<CancellationToken, Task<RoomsResult<RoomState>>> call, string failureTitle,
        string? successAnnouncement, string? connectivitySuffix = null)
    {
        if (IsBusy || _roomId == Guid.Empty) return false;
        SetBusy(true);
        try
        {
            var result = await call(CancellationToken.None);
            var shown = await HandleResultAsync(result, failureTitle, connectivitySuffix);
            var succeeded = result.Status is RoomsResultStatus.Success or RoomsResultStatus.LocalStorageFailed;
            if (succeeded && shown && successAnnouncement is not null) _announcer.Announce(successAnnouncement);
            return succeeded;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RetryAsync()
    {
        ErrorMessage = null;
        ResetBackoff();
        if (_pollCts is not null) WakePolling();
        else await StartPollingAsync();
    }

    private async Task CopyCodeAsync()
    {
        if (!HasCode) return;
        CodeNotice = null;
        CodeError = null;
        try
        {
            await _clipboard.SetTextAsync(CodeText);
            CodeNotice = CopiedNotice;
            _announcer.Announce(CopiedNotice);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo copiar el código de la sala.");
            CodeError = CopyFailedMessage;
        }
    }

    /// <summary>Hoja de compartir nativa. Cerrarla sin compartir no es un error.</summary>
    private async Task ShareCodeAsync()
    {
        if (!HasCode) return;
        CodeNotice = null;
        CodeError = null;
        try
        {
            await _share.RequestAsync(new ShareTextRequest { Title = ShareTitle, Text = BuildShareText() });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo abrir el menú de compartir.");
            CodeError = ShareFailedMessage;
        }
    }

    /// <summary>«Únete a mi sala de estudio en StudyFlow con el código ABCD-EFGH. Vale hasta el 28 de noviembre a las 18:30.»</summary>
    internal string BuildShareText()
    {
        var text = string.Format(CultureInfo.CurrentCulture, AppResources.Room_ShareText, CodeText);
        return _room is { } room && room.CodeExpiresAtUtc != default
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_ShareTextWithExpiry, text,
                RoomMessages.FormatLocal(room.CodeExpiresAtUtc, _time.LocalTimeZone, AppResources.Room_ShareExpiryDateFormat))
            : text;
    }

    // ===================== Temporizador =====================

    private void StartTimer()
    {
        if (_timer is not null || !_isVisible || !_isForeground) return;
        _dispatcher ??= CurrentDispatcher();
        if (_dispatcher is null) return;
        var timer = _dispatcher.CreateTimer();
        timer.Interval = TickInterval;
        timer.IsRepeating = true;
        timer.Tick += OnTimerTick;
        _timer = timer;
        timer.Start();
    }

    private void StopTimer()
    {
        var timer = _timer;
        if (timer is null) return;
        _timer = null;
        timer.Stop();
        timer.Tick -= OnTimerTick;
    }

    private void OnTimerTick(object? sender, EventArgs e) => Tick();

    private IDispatcher? CurrentDispatcher()
    {
        try
        {
            return Dispatcher.GetForCurrentThread();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "No hay dispatcher en este hilo; la cuenta atrás solo se repinta con cada consulta.");
            return null;
        }
    }

    // ===================== Utilidades =====================

    private void MarkAttempted()
    {
        if (_attempted) return;
        _attempted = true;
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowUnknown));
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(CanRemoveParticipants));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        EndCommand.NotifyCanExecuteChanged();
        LeaveCommand.NotifyCanExecuteChanged();
        RegenerateCodeCommand.NotifyCanExecuteChanged();
        CopyCodeCommand.NotifyCanExecuteChanged();
        ShareCodeCommand.NotifyCanExecuteChanged();
    }

    private void NotifyConnection()
    {
        OnPropertyChanged(nameof(IsConnectionLost));
        OnPropertyChanged(nameof(CanRemoveParticipants));
        NotifyCommands();
    }

    private static readonly string[] RoomProperties =
    [
        nameof(HasRoom), nameof(ShowLoading), nameof(ShowUnknown), nameof(IsFromCache), nameof(IsConnectionLost),
        nameof(IsOrganizer), nameof(IsLobby), nameof(IsRunning), nameof(IsPaused), nameof(PlanText), nameof(HasMyStudiedText),
        nameof(PlanBlocks), nameof(HasNextBreak), nameof(IsSessionExpired), nameof(ShowParticipantsLoading), nameof(CanRemoveParticipants),
        nameof(ShowCode), nameof(HasCode), nameof(ShowCodeUnknown), nameof(CodeText), nameof(CodeDescription),
        nameof(CodeExpiryText), nameof(HasCodeExpiry), nameof(ParticipantsTitle), nameof(ShowStart), nameof(CanStart),
        nameof(ShowStartHint), nameof(ShowPause), nameof(ShowResume), nameof(ShowEnd), nameof(ShowLeave), nameof(LeaveHint),
        nameof(ShowSummary), nameof(SummaryText), nameof(SummaryReasonText), nameof(SummarySavedText),
        nameof(HasSummarySavedText), nameof(Summary), nameof(Room)
    ];

    private void NotifyRoom()
    {
        foreach (var name in RoomProperties) OnPropertyChanged(name);
        NotifyCommands();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la sala de estudio.");
        ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }
}

/// <summary>Participante de una sala con su estado por texto e icono (no solo color).</summary>
public sealed class RoomParticipantEntry
{
    public RoomParticipantEntry(RoomParticipant participant, bool organizerView)
    {
        AccountId = participant.AccountId;
        IsMe = participant.IsMe;
        IsOrganizer = participant.IsOrganizer;
        Presence = participant.Presence;
        DisplayName = FriendEntry.NameOrDefault(participant.DisplayName);
        NameText = IsMe ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_NameMe, DisplayName) : DisplayName;
        RoleText = IsOrganizer ? AppResources.Room_OrganizerRole : string.Empty;
        PresenceText = RoomMessages.PresenceText(Presence);
        PresenceIcon = RoomMessages.PresenceIcon(Presence);
        CanRemove = organizerView && !IsMe && !IsOrganizer;
        Description = IsOrganizer
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Room_ParticipantDescriptionOrganizer, NameText,
                PresenceText.ToLower(CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, AppResources.Room_ParticipantDescription, NameText,
                PresenceText.ToLower(CultureInfo.CurrentCulture));
        RemoveDescription = string.Format(CultureInfo.CurrentCulture, AppResources.Room_RemoveDescription, DisplayName);
        Seed = AvatarView.SeedFor(AccountId);
    }

    public Guid AccountId { get; }
    /// <summary>Semilla del color del avatar (Id público).</summary>
    public string Seed { get; }
    /// <summary>Punto de presencia (§10) junto al avatar: solo mientras estudia; el estado va también en texto.</summary>
    public bool IsStudying => Presence == RoomPresence.Studying;
    /// <summary>«Estudiando · Organiza».</summary>
    public string DetailLine => HasRole ? PresenceText + AppResources.Common_Separator + RoleText : PresenceText;
    public bool IsMe { get; }
    public bool IsOrganizer { get; }
    public RoomPresence Presence { get; }
    public string DisplayName { get; }
    /// <summary>«Ana» o «Ana (tú)».</summary>
    public string NameText { get; }
    /// <summary>«Organiza» o vacío.</summary>
    public string RoleText { get; }
    public bool HasRole => RoleText.Length > 0;
    /// <summary>«Estudiando», «Descansando», «En espera» o «Sin conexión».</summary>
    public string PresenceText { get; }
    public string PresenceIcon { get; }
    /// <summary>El organizador puede expulsar a esta persona.</summary>
    public bool CanRemove { get; }
    /// <summary>«Ana (organiza): estudiando».</summary>
    public string Description { get; }
    public string RemoveDescription { get; }

    internal bool HasSameContent(RoomParticipantEntry other) =>
        AccountId == other.AccountId && Description == other.Description && CanRemove == other.CanRemove;
}
