using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>ChallengeDetailPage</c>: periodo, tiempo restante, progreso colectivo, participantes (la propia persona
/// primero y el resto por nombre, nunca por minutos) y las acciones que permiten el estado y el rol (<see cref="ChallengeDetail.CanRespondToInvitation"/>,
/// <see cref="ChallengeDetail.CanChangeGoal"/>, <see cref="ChallengeDetail.CanManageInvitations"/>,
/// <see cref="ChallengeDetail.CanLeave"/>). Recibe <see cref="ChallengeIdParameter"/> por navegación. Si el reto ya no
/// está disponible (404), avisa y vuelve atrás. Mientras la página está visible escucha
/// <see cref="IAuthenticatedApiCaller.AccountChanged"/> y <see cref="IChallengesService.ContributionsSynced"/>.
/// </summary>
public sealed class ChallengeDetailViewModel : BaseViewModel, IQueryAttributable
{
    public const string Route = "reto";
    public const string ChallengeIdParameter = "challengeId";
    public static string DefaultTitle => AppResources.ChallengeDetail_DefaultTitle;
    public static string StaleText => AppResources.ChallengeDetail_Stale;
    public static string LoadingDescription => AppResources.ChallengeDetail_Loading;

    // Diálogos y avisos.
    public static string GoalSaveAction => AppResources.ChallengeDetail_GoalSaveAction;
    public static string ChangeGoalTitle => AppResources.ChallengeDetail_ChangeGoalTitle;
    public static string DeclineTitle => AppResources.ChallengeDetail_DeclineTitle;
    public static string DeclineAction => AppResources.ChallengeDetail_DeclineAction;
    public static string InviteTitle => AppResources.ChallengeDetail_InviteTitle;
    public static string RevokeTitle => AppResources.ChallengeDetail_RevokeTitle;
    public static string RevokeAction => AppResources.ChallengeDetail_RevokeAction;
    public static string LeaveTitle => AppResources.ChallengeDetail_LeaveTitle;
    public static string LeaveAction => AppResources.ChallengeDetail_LeaveAction;
    public static string CancelChallengeTitle => AppResources.ChallengeDetail_CancelChallengeTitle;
    public static string CancelChallengeAction => AppResources.ChallengeDetail_CancelChallengeAction;
    public static string StayAction => AppResources.ChallengeDetail_StayAction;
    public static string CancelText => AppResources.Common_Cancel;
    public static string NoFriendsToInviteTitle => AppResources.ChallengeDetail_NoFriendsToInviteTitle;
    public static string NoFriendsToInviteMessage => AppResources.ChallengeDetail_NoFriendsToInvite;
    public static string FriendsUnavailableTitle => AppResources.ChallengeDetail_FriendsUnavailableTitle;
    public static string AcceptFailedTitle => AppResources.ChallengeDetail_AcceptFailedTitle;
    public static string DeclineFailedTitle => AppResources.ChallengeDetail_DeclineFailedTitle;
    public static string GoalFailedTitle => AppResources.ChallengeDetail_GoalFailedTitle;
    public static string InviteFailedTitle => AppResources.ChallengeDetail_InviteFailedTitle;
    public static string RevokeFailedTitle => AppResources.ChallengeDetail_RevokeFailedTitle;
    public static string LeaveFailedTitle => AppResources.ChallengeDetail_LeaveFailedTitle;
    public static string AcceptedAnnouncement => AppResources.ChallengeDetail_AcceptedAnnouncement;
    public static string DeclinedAnnouncement => AppResources.ChallengeDetail_DeclinedAnnouncement;
    public static string GoalChangedAnnouncement => AppResources.ChallengeDetail_GoalChangedAnnouncement;
    public static string InvitedAnnouncement => AppResources.ChallengeDetail_InvitedAnnouncement;
    public static string RevokedAnnouncement => AppResources.ChallengeDetail_RevokedAnnouncement;
    public static string LeftAnnouncement => AppResources.ChallengeDetail_LeftAnnouncement;
    public static string CancelledAnnouncement => AppResources.ChallengeDetail_CancelledAnnouncement;

    private readonly IChallengesService _challenges;
    private readonly IFriendsService _friends;
    private readonly IAuthenticatedApiCaller _account;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly IHapticService _haptics;
    private readonly ILogger<ChallengeDetailViewModel> _logger;
    private readonly TimeProvider _time;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _backgroundTask = Task.CompletedTask;
    private Task _refreshTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _attempted;
    private bool _closing;
    private bool _isRefreshing;
    private Guid? _shownAccountId;
    private Guid _challengeId;
    private ChallengeDetail? _detail;
    // Ya llegó un detalle del servidor (no de la caché) con el que comparar el distintivo.
    private bool _hasServerBaseline;
    private bool _animateBadge;
    private bool _requiresSignIn;
    private string _signInMessage = ChallengeMessages.NotSignedInMessage;
    private string? _staleNotice;

    /// <param name="time">Reloj y zona horaria de las fechas mostradas; por defecto, los del sistema.</param>
    public ChallengeDetailViewModel(IChallengesService challenges, IFriendsService friends, IAuthenticatedApiCaller account,
        IDialogService dialogs, INavigationService navigation, IAccessibilityAnnouncer announcer,
        IHapticService haptics, ILogger<ChallengeDetailViewModel> logger, TimeProvider? time = null)
    {
        _haptics = haptics;
        _challenges = challenges;
        _friends = friends;
        _account = account;
        _dialogs = dialogs;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(token => LoadAsync(force: true, token)), OnUnexpectedErrorAsync,
            () => !IsBusy && !RequiresSignIn);
        AcceptCommand = new AsyncRelayCommand(AcceptAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && CanRespond);
        DeclineCommand = new AsyncRelayCommand(DeclineAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && CanRespond);
        ChangeGoalCommand = new AsyncRelayCommand(ChangeGoalAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && CanChangeGoal);
        InviteCommand = new AsyncRelayCommand(InviteAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && CanManageInvitations);
        RevokeInvitationCommand = new AsyncRelayCommand<ChallengeParticipantEntry>(RevokeInvitationAsync, OnUnexpectedErrorAsync);
        LeaveCommand = new AsyncRelayCommand(LeaveAsync, OnUnexpectedErrorAsync, () => !IsBusy && !IsOffline && CanLeave);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnNavigationErrorAsync);
    }

    /// <summary>Parámetros de navegación para abrir el reto <paramref name="challengeId"/>.</summary>
    public static Dictionary<string, object> BuildParameters(Guid challengeId) => new() { [ChallengeIdParameter] = challengeId };

    public Guid ChallengeId => _challengeId;

    /// <summary>Detalle mostrado (del servidor o de la caché), o null.</summary>
    public ChallengeDetail? Detail => _detail;

    // ===================== Presentación =====================

    public string Title => _detail?.Summary.Title ?? DefaultTitle;
    public string StatusText => _detail is { } d ? ChallengeMessages.StatusText(d.Summary) : string.Empty;
    public string StatusIcon => _detail is { } d ? ChallengeMessages.StatusIcon(d.Summary) : string.Empty;

    /// <summary>«Del 24 al 30 de noviembre» en la zona del reto.</summary>
    public string PeriodText => _detail is { } d
        ? ChallengeMessages.FormatPeriod(d.Summary.StartUtc, d.Summary.EndUtc, ChallengeZone(d))
        : string.Empty;

    /// <summary>La zona del reto no tiene la misma hora que la del dispositivo: se muestran las dos.</summary>
    public bool HasLocalPeriod => _detail is { } d &&
        !ChallengeMessages.SameClock(ChallengeZone(d), _time.LocalTimeZone, d.Summary.StartUtc, d.Summary.EndUtc);

    /// <summary>«Hora del reto (Europe/Madrid): del lunes 24 de noviembre a las 00:00 al…».</summary>
    public string ChallengeZonePeriodText => HasLocalPeriod
        ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_ChallengeZonePeriod, _detail!.Summary.TimeZoneId,
            Lower(ChallengeMessages.FormatPeriodWithTime(_detail.Summary.StartUtc, _detail.Summary.EndUtc, ChallengeZone(_detail))))
        : string.Empty;

    /// <summary>«En tu hora: del lunes 24 de noviembre a las 06:00 al…».</summary>
    public string LocalPeriodText => HasLocalPeriod
        ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_LocalPeriod,
            Lower(ChallengeMessages.FormatPeriodWithTime(_detail!.Summary.StartUtc, _detail.Summary.EndUtc, _time.LocalTimeZone)))
        : string.Empty;

    /// <summary>«Empieza en 2 días», «Quedan 5 h»…; vacío si ya terminó.</summary>
    public string TimeRemainingText => _detail is { } d ? ChallengeMessages.TimeRemainingText(d.Summary, _time.GetUtcNow()) : string.Empty;
    public bool HasTimeRemaining => TimeRemainingText.Length > 0;

    /// <summary>«Organizas este reto» o «Organiza Ana».</summary>
    public string OrganizerText => _detail is not { } d ? string.Empty
        : d.Summary.IsOrganizer ? AppResources.ChallengeDetail_YouOrganize
        : string.IsNullOrWhiteSpace(d.Summary.OrganizerName) ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_OrganizedBy, d.Summary.OrganizerName.Trim());
    public bool HasOrganizerText => OrganizerText.Length > 0;

    /// <summary>«3 de 4 han cumplido».</summary>
    public string CollectiveText => _detail is { } d ? ChallengeMessages.MetText(d.Summary.MetCount, d.Summary.ActiveCount) : string.Empty;
    public string CollectiveDescription =>
        string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_CollectiveDescription, CollectiveText);
    /// <summary>El progreso colectivo tiene sentido (no cancelado ni invitación sin responder).</summary>
    public bool ShowCollective => _detail is { } d && d.Summary.Status != ChallengeStatus.Cancelled && !d.Summary.IsInvitation;

    /// <summary>Segmentos de la barra del grupo: uno por participante activo (§10).</summary>
    public int ActiveCount => _detail?.Summary.ActiveCount ?? 0;
    /// <summary>Segmentos hechos: quienes han cumplido su meta.</summary>
    public int MetCount => _detail?.Summary.MetCount ?? 0;

    /// <summary>Hero del detalle (§11): «Progreso del grupo · 3 de 4».</summary>
    public string GroupHeroText => string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_GroupHero, MetCount, ActiveCount);

    /// <summary>«Tu meta: 90 min. Llevas 45 min.», «Fija tu meta al aceptar.» o «Has abandonado este reto.».</summary>
    public string MySummaryText
    {
        get
        {
            if (_detail is not { } d) return string.Empty;
            var s = d.Summary;
            if (s.IsInvitation) return AppResources.ChallengeDetail_MySummaryInvited;
            if (s.MyState == ChallengeParticipantState.Left) return AppResources.ChallengeDetail_MySummaryLeft;
            if (s.MyState == ChallengeParticipantState.Active && s.MyGoalMinutes is { } goal)
                return string.Format(CultureInfo.CurrentCulture,
                    s.HasMetMyGoal ? AppResources.ChallengeDetail_MySummaryMet : AppResources.ChallengeDetail_MySummaryProgress,
                    goal, s.MyMinutes);
            return string.Empty;
        }
    }
    public bool HasMySummary => MySummaryText.Length > 0;

    /// <summary>Resultado provisional (dentro de las 48 h de envío).</summary>
    public bool ShowProvisional => _detail is { IsProvisional: true } || _detail?.Summary.Status == ChallengeStatus.Grading;

    /// <summary>Distintivo «Reto conseguido».</summary>
    public bool EarnedBadge => _detail?.Summary.EarnedBadge ?? false;
    /// <summary>True solo en la carga en la que el distintivo se consigue con el reto abierto: entonces aparece animado.</summary>
    public bool AnimateBadge { get => _animateBadge; private set => SetProperty(ref _animateBadge, value); }
    public string BadgeText => ChallengeMessages.BadgeText;

    public bool IsCancelled => _detail?.Summary.Status == ChallengeStatus.Cancelled;
    public string CancelReasonText => IsCancelled ? ChallengeMessages.CancelReasonText(_detail!.CancelReason) : string.Empty;

    /// <summary>
    /// Participantes (activos, que abandonaron o rechazaron): la propia persona primero y el resto en orden alfabético
    /// (<see cref="ChallengeMessages.OrderParticipants"/>); nunca por minutos.
    /// </summary>
    public ObservableCollection<ChallengeParticipantEntry> Participants { get; } = [];

    /// <summary>Invitaciones pendientes (solo las ve el organizador), con «Retirar» antes del inicio.</summary>
    public ObservableCollection<ChallengeParticipantEntry> PendingInvitations { get; } = [];
    public bool HasPendingInvitations => PendingInvitations.Count > 0;

    // ===================== Acciones disponibles =====================

    public bool CanRespond => ShowContent && _detail!.CanRespondToInvitation;
    public bool CanChangeGoal => ShowContent && _detail!.CanChangeGoal;
    public bool CanManageInvitations => ShowContent && _detail!.CanManageInvitations;
    public bool CanLeave => ShowContent && _detail!.CanLeave;
    /// <summary>
    /// Sin conexión (el reto viene de la caché tras un fallo) las acciones que necesitan red se deshabilitan y la página lo
    /// dice (§12).
    /// </summary>
    public bool IsOffline => HasStaleNotice;
    public bool LeavingCancelsChallenge => ShowContent && _detail!.LeavingCancelsChallenge;
    /// <summary>Hay alguna acción de participante (cambiar meta, invitar, abandonar).</summary>
    public bool ShowActions => CanChangeGoal || CanManageInvitations || CanLeave;
    public string LeaveButtonText => LeavingCancelsChallenge ? CancelChallengeAction : AppResources.ChallengeDetail_LeaveButton;
    public string LeaveHint => LeavingCancelsChallenge
        ? AppResources.ChallengeDetail_LeaveCancelsHint
        : AppResources.ChallengeDetail_LeaveHint;

    // ===================== Estados =====================

    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) NotifyDetail(); }
    }

    public string SignInMessage
    {
        get => _signInMessage;
        private set { if (SetProperty(ref _signInMessage, value)) OnPropertyChanged(nameof(IsSessionExpired)); }
    }

    /// <summary>Hay cuenta pero la sesión caducó: la bienvenida de Juntos pide volver a entrar en vez de crear una cuenta.</summary>
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == ChallengeMessages.SessionExpiredMessage;

    /// <summary>Hay reto que mostrar (del servidor o la caché) y sesión.</summary>
    public bool ShowContent => _detail is not null && !RequiresSignIn;

    /// <summary>No se ha podido cargar y no hay copia anterior.</summary>
    public bool ShowUnknown => _attempted && _detail is null && !RequiresSignIn && !IsBusy && !_closing;

    public bool ShowBusyIndicator => IsBusy && !_isRefreshing;

    public string? StaleNotice
    {
        get => _staleNotice;
        private set
        {
            if (!SetProperty(ref _staleNotice, value)) return;
            OnPropertyChanged(nameof(HasStaleNotice));
            OnPropertyChanged(nameof(IsOffline));
            NotifyCommands();
        }
    }

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    /// <summary>Estado del <c>RefreshView</c>: al tirar hacia abajo se vuelve a pedir el reto al servidor.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        set
        {
            if (!SetProperty(ref _isRefreshing, value)) return;
            OnPropertyChanged(nameof(ShowBusyIndicator));
            if (value) _refreshTask = RefreshFromViewAsync();
        }
    }

    // ===================== Comandos =====================

    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Pide la meta (explicando qué se comparte) y acepta la invitación.</summary>
    public AsyncRelayCommand AcceptCommand { get; }
    /// <summary>Confirma y rechaza la invitación; después vuelve atrás.</summary>
    public AsyncRelayCommand DeclineCommand { get; }
    /// <summary>Pide la meta nueva (antes del inicio).</summary>
    public AsyncRelayCommand ChangeGoalCommand { get; }
    /// <summary>Elige una amistad que no esté ya en el reto y la invita (organizador, antes del inicio).</summary>
    public AsyncRelayCommand InviteCommand { get; }
    /// <summary>Confirma y retira una invitación pendiente.</summary>
    public AsyncRelayCommand<ChallengeParticipantEntry> RevokeInvitationCommand { get; }
    /// <summary>Confirma (avisando si cancela el reto para todos) y abandona.</summary>
    public AsyncRelayCommand LeaveCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }

    // ===================== Ciclo de vida =====================

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue(ChallengeIdParameter, out var value)) return;
        var id = value switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, out var parsed) => parsed,
            _ => Guid.Empty
        };
        if (id == _challengeId) return;
        _challengeId = id;
        _closing = false;
        _attempted = false;
        ClearDetail();
    }

    /// <summary>Al aparecer: escucha la cuenta y las sincronizaciones y carga el reto (caché primero, luego servidor).</summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _account.AccountChanged -= OnAccountChanged;
        _account.AccountChanged += OnAccountChanged;
        _challenges.ContributionsSynced -= OnContributionsSynced;
        _challenges.ContributionsSynced += OnContributionsSynced;
        if (_attempted && _account.CurrentAccountId != _shownAccountId) ResetForAccountChange();
        // Si el cierre (404 o rechazo) llegó con la página oculta no se pudo avisar ni volver atrás: se vuelve a cargar y,
        // si el reto sigue sin estar disponible, el 404 avisa y vuelve atrás con la página ya visible.
        _closing = false;
        return RunAsync(token => LoadAsync(force: false, token));
    }

    /// <summary>Al salir: deja de escuchar los eventos y cancela la operación en curso.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _account.AccountChanged -= OnAccountChanged;
        _challenges.ContributionsSynced -= OnContributionsSynced;
        _operationCts?.Cancel();
    }

    /// <summary>Espera a que termine la recarga lanzada por el último evento (para tests).</summary>
    internal Task WhenBackgroundHandledAsync() => _backgroundTask;

    /// <summary>Espera a que termine la recarga lanzada por «tirar para actualizar» (para tests).</summary>
    internal Task WhenRefreshHandledAsync() => _refreshTask;

    private void OnAccountChanged(object? sender, EventArgs e) => Post(static vm => vm.HandleAccountChanged());

    private void OnContributionsSynced(object? sender, EventArgs e) => Post(static vm => vm.HandleContributionsSynced());

    private void Post(Action<ChallengeDetailViewModel> action)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) action(this);
        else context.Post(state => action((ChallengeDetailViewModel)state!), this);
    }

    private void HandleAccountChanged()
    {
        if (!_isVisible) return;
        var message = RequiresSignIn ? SignInMessage : ChallengeMessages.SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            ShowSignInRequired(message);
            return;
        }
        // Otra cuenta: el servicio dirá si también participa (si no, NotFound y se vuelve atrás).
        _backgroundTask = RunAsync(token => LoadAsync(force: false, token));
    }

    private void HandleContributionsSynced()
    {
        if (!_isVisible || !ShowContent || IsBusy) return;
        _backgroundTask = RunAsync(token => LoadAsync(force: false, token, cacheOnly: true));
    }

    private async Task RefreshFromViewAsync()
    {
        if (IsBusy || RequiresSignIn)
        {
            IsRefreshing = false;
            return;
        }
        await RunAsync(token => LoadAsync(force: true, token));
    }

    // ===================== Carga =====================

    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy || _closing) return;
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        SetBusy(true);
        try
        {
            await operation(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Operación del reto cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en el detalle del reto.");
            if (!cts.IsCancellationRequested) ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            SetBusy(false);
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Sin <paramref name="force"/> muestra la caché en cuanto llega y después la refresca desde el servidor (salvo con
    /// <paramref name="cacheOnly"/>, tras una sincronización que ya actualizó la caché).
    /// </summary>
    private async Task LoadAsync(bool force, CancellationToken token, bool cacheOnly = false)
    {
        if (_challengeId == Guid.Empty)
        {
            await CloseAsNotFoundAsync();
            return;
        }
        var generation = _generation;
        ErrorMessage = null;
        var result = await _challenges.GetChallengeAsync(_challengeId, force, token);
        if (await IsHandledAsync(generation, token, result)) return;
        if (!force && !cacheOnly && result.IsSuccess && result.Value is { IsFromCache: true } cached)
        {
            ApplyDetail(cached);
            result = await _challenges.GetChallengeAsync(_challengeId, forceRefresh: true, token);
            if (await IsHandledAsync(generation, token, result)) return;
        }
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();
        if (result.Value is { } detail) ApplyDetail(detail);
        if (result.IsSuccess)
        {
            if (!cacheOnly) StaleNotice = null;
            return;
        }
        StaleNotice = result.Value is not null ? StaleText : null;
        ErrorMessage = ChallengeMessages.DescribeFailure(result);
        _announcer.Announce(ErrorMessage);
    }

    /// <summary>Respuesta descartada (cancelada o de otra cuenta) o ya gestionada (sesión, 404).</summary>
    private async Task<bool> IsHandledAsync(int generation, CancellationToken token, ChallengesResult result)
    {
        if (token.IsCancellationRequested || generation != _generation) return true;
        if (HandleAccountFailure(result)) return true;
        if (result.Status != ChallengesResultStatus.NotFound) return false;
        ClearDetail();
        await CloseAsNotFoundAsync();
        return true;
    }

    private bool HandleAccountFailure(ChallengesResult result)
    {
        switch (result.Status)
        {
            case ChallengesResultStatus.NotSignedIn:
                ResetForAccountChange();
                ShowSignInRequired(ChallengeMessages.NotSignedInMessage);
                return true;
            case ChallengesResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(ChallengeMessages.SessionExpiredMessage);
                return true;
            case ChallengesResultStatus.AccountChanged:
                // Lo gestiona HandleAccountChanged al llegar el evento.
                ResetForAccountChange();
                return true;
            default:
                return false;
        }
    }

    /// <summary>«Reto no disponible / Este reto ya no está disponible» y vuelta atrás (si la página sigue visible).</summary>
    private async Task CloseAsNotFoundAsync()
    {
        _closing = true;
        MarkAttempted();
        if (!_isVisible) return;
        await _dialogs.ShowAlertAsync(ChallengeMessages.NotFoundTitle, ChallengeMessages.NotFoundMessage);
        await GoBackAsync();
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
            _logger.LogWarning(ex, "No se pudo volver atrás desde el detalle de un reto.");
            ErrorMessage = ChallengeMessages.NotFoundMessage;
        }
    }

    private void ApplyDetail(ChallengeDetail detail)
    {
        // Conseguir el distintivo mientras se mira el reto vibra una vez y lo hace aparecer con animación. No cuenta al
        // abrirlo ya cumplido ni cuando la caché decía «sin distintivo» y la primera respuesta del servidor lo trae: la
        // línea base es el primer detalle que llega del servidor.
        var badgeJustEarned = _hasServerBaseline && detail.Summary.EarnedBadge
            && _detail is { Summary.EarnedBadge: false } previous && previous.Summary.Id == detail.Summary.Id;
        if (!detail.IsFromCache) _hasServerBaseline = true;
        // Antes de avisar del detalle: la vista lee AnimateBadge cuando el distintivo pasa a visible.
        AnimateBadge = badgeJustEarned;
        _detail = detail;
        if (badgeJustEarned) _haptics.Perform(HapticKind.Click);
        Replace(Participants, ChallengeMessages.OrderParticipants(detail.Participants
            .Where(p => p.State is not (ChallengeParticipantState.Invited or ChallengeParticipantState.Revoked))));
        Replace(PendingInvitations, detail.PendingInvitations);
        NotifyDetail();
    }

    /// <summary>Sustituye la lista solo si cambia (nunca se reordena por minutos).</summary>
    private static void Replace(ObservableCollection<ChallengeParticipantEntry> target, IEnumerable<ChallengeParticipant> participants)
    {
        var entries = participants.Select(p => new ChallengeParticipantEntry(p)).ToList();
        if (entries.Count == target.Count && entries.Zip(target).All(pair => pair.First.HasSameContent(pair.Second))) return;
        target.Clear();
        foreach (var entry in entries) target.Add(entry);
    }

    private void ClearDetail()
    {
        _detail = null;
        _hasServerBaseline = false;
        AnimateBadge = false;
        Participants.Clear();
        PendingInvitations.Clear();
        StaleNotice = null;
        ErrorMessage = null;
        NotifyDetail();
    }

    private void ResetForAccountChange()
    {
        _generation++;
        _shownAccountId = null;
        ClearDetail();
        _attempted = false;
        RequiresSignIn = false;
        NotifyDetail();
    }

    private void ShowSignInRequired(string message)
    {
        SignInMessage = message;
        _attempted = true;
        RequiresSignIn = true;
        NotifyDetail();
    }

    private void MarkAttempted()
    {
        if (_attempted) return;
        _attempted = true;
        OnPropertyChanged(nameof(ShowUnknown));
    }

    // ===================== Acciones =====================

    private async Task AcceptAsync()
    {
        if (IsBusy || !CanRespond) return;
        var goal = await ChallengeGoalPrompt.AskToAcceptAsync(_dialogs, Title);
        if (goal is null || !CanRespond) return;
        await RunActionAsync(token => _challenges.AcceptAsync(_challengeId, goal.Value, token), AcceptFailedTitle,
            AcceptedAnnouncement);
    }

    private async Task DeclineAsync()
    {
        if (IsBusy || !CanRespond) return;
        var message = string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_DeclineMessage, Title);
        if (!await _dialogs.ConfirmAsync(DeclineTitle, message, DeclineAction, CancelText) || !CanRespond) return;
        var generation = _generation;
        var declined = false;
        await RunAsync(async token =>
        {
            var result = await _challenges.DeclineAsync(_challengeId, token);
            if (await IsHandledAsync(generation, token, result)) return;
            if (!result.IsSuccess)
            {
                await _dialogs.ShowAlertAsync(DeclineFailedTitle, ChallengeMessages.DescribeFailure(result));
                return;
            }
            _announcer.Announce(DeclinedAnnouncement);
            declined = true;
        });
        if (!declined) return;
        // La invitación ya no existe: se vuelve a «Retos» sin volver a cargar el reto.
        _closing = true;
        await GoBackAsync();
    }

    private async Task ChangeGoalAsync()
    {
        if (IsBusy || !CanChangeGoal) return;
        var current = _detail!.Summary.MyGoalMinutes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var goal = await ChallengeGoalPrompt.AskAsync(_dialogs, ChangeGoalTitle,
            string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_ChangeGoalIntro, ChallengeMessages.GoalHelp),
            current, GoalSaveAction);
        if (goal is null || !CanChangeGoal) return;
        await RunActionAsync(token => _challenges.UpdateGoalAsync(_challengeId, goal.Value, token), GoalFailedTitle,
            GoalChangedAnnouncement);
    }

    private async Task InviteAsync()
    {
        if (IsBusy || !CanManageInvitations) return;
        var occupied = _detail!.Participants.Count(p => p.State is ChallengeParticipantState.Active or ChallengeParticipantState.Invited);
        if (occupied >= ChallengeRules.MaxParticipants)
        {
            await _dialogs.ShowAlertAsync(InviteFailedTitle, ChallengeMessages.ParticipantLimitMessage);
            return;
        }
        var candidates = await GetInviteCandidatesAsync();
        if (candidates is null) return;
        if (candidates.Count == 0)
        {
            await _dialogs.ShowAlertAsync(NoFriendsToInviteTitle, NoFriendsToInviteMessage);
            return;
        }
        var labels = BuildUniqueLabels(candidates);
        var choice = await _dialogs.ChooseAsync(InviteTitle, CancelText, null, labels);
        var index = choice is null ? -1 : Array.IndexOf(labels, choice);
        if (index < 0 || !CanManageInvitations) return;
        var accountId = candidates[index].AccountId;
        await RunActionAsync(token => _challenges.InviteAsync(_challengeId, new[] { accountId }, token), InviteFailedTitle,
            InvitedAnnouncement);
    }

    /// <summary>
    /// Amistades que se pueden invitar: todas menos quienes participan, abandonaron o ya están invitados (a quien rechazó,
    /// fue retirado o salió antes del inicio se le puede volver a invitar). Null si no se han podido cargar (ya se ha avisado).
    /// </summary>
    private async Task<IReadOnlyList<FriendItem>?> GetInviteCandidatesAsync()
    {
        IReadOnlyList<FriendItem>? candidates = null;
        var generation = _generation;
        await RunAsync(async token =>
        {
            // Sin caché: una amistad aceptada después de abrir «Amigos» debe aparecer entre los candidatos.
            var result = await _friends.GetSummaryAsync(forceRefresh: true, token);
            if (token.IsCancellationRequested || generation != _generation) return;
            if (result.Value is not { } summary)
            {
                await _dialogs.ShowAlertAsync(FriendsUnavailableTitle, ChallengeMessages.DescribeFriendsFailure(result));
                return;
            }
            // Antes del inicio, quien salió (Left) cuenta como si hubiera rechazado: se le puede volver a invitar.
            var leftCanBeReinvited = _detail?.Summary.Status == ChallengeStatus.Pending;
            var taken = _detail?.Participants
                .Where(p => p.AccountId is not null &&
                            p.State is not (ChallengeParticipantState.Declined or ChallengeParticipantState.Revoked) &&
                            !(leftCanBeReinvited && p.State == ChallengeParticipantState.Left))
                .Select(p => p.AccountId!.Value)
                .ToHashSet() ?? [];
            candidates = summary.Friends.Where(f => !taken.Contains(f.AccountId)).ToList();
        });
        return candidates;
    }

    /// <summary>Nombres para la hoja de acciones; si se repiten, «Ana (2)».</summary>
    internal static string[] BuildUniqueLabels(IReadOnlyList<FriendItem> friends)
    {
        var labels = new string[friends.Count];
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < friends.Count; i++)
        {
            var name = FriendEntry.NameOrDefault(friends[i].DisplayName);
            used[name] = used.TryGetValue(name, out var count) ? count + 1 : 1;
            labels[i] = used[name] == 1 ? name : $"{name} ({used[name]})";
        }
        return labels;
    }

    private async Task RevokeInvitationAsync(ChallengeParticipantEntry? entry)
    {
        if (entry?.AccountId is not { } accountId || IsBusy || IsOffline || !CanManageInvitations) return;
        var message = string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_RevokeMessage, entry.DisplayName);
        if (!await _dialogs.ConfirmAsync(RevokeTitle, message, RevokeAction, CancelText) || !CanManageInvitations) return;
        await RunActionAsync(token => _challenges.RevokeInvitationAsync(_challengeId, accountId, token), RevokeFailedTitle,
            RevokedAnnouncement);
    }

    private async Task LeaveAsync()
    {
        if (IsBusy || !CanLeave) return;
        var cancels = LeavingCancelsChallenge;
        var title = cancels ? CancelChallengeTitle : LeaveTitle;
        var message = cancels
            ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_CancelChallengeMessage, Title)
            : _detail?.Summary.Status == ChallengeStatus.Pending
                ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_LeaveBeforeStartMessage, Title)
                : string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_LeaveMessage, Title);
        var accept = cancels ? CancelChallengeAction : LeaveAction;
        if (!await _dialogs.ConfirmAsync(title, message, accept, StayAction) || !CanLeave) return;
        // Un invitado que sale antes del inicio deja de ver el reto: el servidor responde 200 con «left» y «pending»
        // (servidores anteriores, 404). Ambos son una baja correcta, no «Reto no disponible».
        var guestBeforeStart = !cancels && _detail!.Summary.Status == ChallengeStatus.Pending;
        await RunActionAsync(token => _challenges.LeaveAsync(_challengeId, token), LeaveFailedTitle,
            cancels ? CancelledAnnouncement : LeftAnnouncement, notFoundMeansDone: guestBeforeStart);
    }

    /// <summary>
    /// Ejecuta una acción que devuelve el reto actualizado: lo aplica o avisa del fallo en una alerta. Con
    /// <paramref name="notFoundMeansDone"/>, un 404 (o un 200 de invitado que sale antes del inicio) cuenta como baja: se anuncia y se vuelve atrás (el reto ya no se ve).
    /// </summary>
    private async Task RunActionAsync(Func<CancellationToken, Task<ChallengesResult<ChallengeDetail>>> call, string failureTitle,
        string successAnnouncement, bool notFoundMeansDone = false)
    {
        var generation = _generation;
        ErrorMessage = null;
        var gone = false;
        await RunAsync(async token =>
        {
            var result = await call(token);
            // 200 con «left» antes del inicio (o 404 de servidores anteriores): el reto ya no se ve.
            var leftForGood = result.Status == ChallengesResultStatus.NotFound ||
                              result is { IsSuccess: true, Value.Summary.IsGuestLeftBeforeStart: true };
            if (notFoundMeansDone && leftForGood && !token.IsCancellationRequested && generation == _generation)
            {
                _announcer.Announce(successAnnouncement);
                gone = true;
                return;
            }
            if (await IsHandledAsync(generation, token, result)) return;
            if (result.IsSuccess && result.Value is { } detail)
            {
                ApplyDetail(detail);
                StaleNotice = null;
                _announcer.Announce(successAnnouncement);
                return;
            }
            var message = result.Status == ChallengesResultStatus.ValidationFailed
                ? ChallengeMessages.FieldError(result, ChallengeFields.GoalMinutes)
                  ?? ChallengeMessages.FieldError(result, ChallengeFields.AccountIds)
                  ?? CommonMessages.CheckDataMessage
                : ChallengeMessages.DescribeFailure(result);
            await _dialogs.ShowAlertAsync(failureTitle, message);
            // El estado del reto cambió en el servidor (empezó, terminó…): se trae el actual.
            if (result.Status is ChallengesResultStatus.ChallengeStarted or ChallengesResultStatus.ChallengeEnded
                or ChallengesResultStatus.Forbidden or ChallengesResultStatus.NotFriends)
                await LoadAsync(force: true, token);
        });
        if (!gone) return;
        // Como al rechazar: se vuelve a «Retos» sin volver a cargar el reto.
        _closing = true;
        await GoBackAsync();
    }

    // ===================== Utilidades =====================

    private TimeZoneInfo ChallengeZone(ChallengeDetail detail) =>
        ChallengeMessages.ResolveZone(detail.Summary.TimeZoneId, _time.LocalTimeZone);

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLower(text[0], CultureInfo.CurrentCulture) + text[1..];

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(ShowBusyIndicator));
        OnPropertyChanged(nameof(ShowUnknown));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        AcceptCommand.NotifyCanExecuteChanged();
        DeclineCommand.NotifyCanExecuteChanged();
        ChangeGoalCommand.NotifyCanExecuteChanged();
        InviteCommand.NotifyCanExecuteChanged();
        LeaveCommand.NotifyCanExecuteChanged();
    }

    private static readonly string[] DetailProperties =
    [
        nameof(Title), nameof(StatusText), nameof(StatusIcon), nameof(PeriodText), nameof(HasLocalPeriod),
        nameof(ChallengeZonePeriodText), nameof(LocalPeriodText), nameof(TimeRemainingText), nameof(HasTimeRemaining),
        nameof(OrganizerText), nameof(HasOrganizerText), nameof(CollectiveText),
        nameof(ActiveCount), nameof(MetCount), nameof(GroupHeroText),
        nameof(CollectiveDescription), nameof(ShowCollective), nameof(MySummaryText), nameof(HasMySummary),
        nameof(ShowProvisional), nameof(EarnedBadge), nameof(IsCancelled), nameof(CancelReasonText),
        nameof(HasPendingInvitations), nameof(CanRespond), nameof(CanChangeGoal), nameof(CanManageInvitations),
        nameof(CanLeave), nameof(LeavingCancelsChallenge), nameof(ShowActions), nameof(LeaveButtonText), nameof(LeaveHint),
        nameof(ShowContent), nameof(ShowUnknown), nameof(Detail), nameof(IsSessionExpired)
    ];

    private void NotifyDetail()
    {
        foreach (var name in DetailProperties) OnPropertyChanged(name);
        NotifyCommands();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en el detalle del reto.");
        ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir la cuenta desde el detalle de un reto.");
        ErrorMessage = AppResources.ChallengeDetail_OpenAccountFailed;
        return Task.CompletedTask;
    }
}

/// <summary>Participante (o invitación pendiente) en el detalle de un reto.</summary>
public sealed class ChallengeParticipantEntry
{
    public static string MetText => AppResources.ChallengeDetail_ParticipantMet;
    public static string NotMetText => AppResources.ChallengeDetail_ParticipantNotMet;

    public ChallengeParticipantEntry(ChallengeParticipant participant)
    {
        AccountId = participant.AccountId;
        State = participant.State;
        IsMe = participant.IsMe;
        IsOrganizer = participant.IsOrganizer;
        Met = participant.Met;
        DisplayName = FriendEntry.NameOrDefault(participant.DisplayName);
        NameText = IsMe ? string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_ParticipantMe, DisplayName) : DisplayName;
        RoleText = IsOrganizer ? AppResources.ChallengeDetail_ParticipantOrganizerRole : string.Empty;
        ShowProgress = State == ChallengeParticipantState.Active && participant.GoalMinutes is not null;
        Progress = participant.Progress;
        ProgressText = ShowProgress ? ChallengeMessages.ProgressText(participant.CountedSeconds, participant.GoalMinutes) : string.Empty;
        StateText = State switch
        {
            ChallengeParticipantState.Active => Met ? MetText : NotMetText,
            ChallengeParticipantState.Left => AppResources.ChallengeDetail_ParticipantLeft,
            ChallengeParticipantState.Declined => AppResources.ChallengeDetail_ParticipantDeclined,
            ChallengeParticipantState.Invited => AppResources.ChallengeMessages_InvitationStatus,
            _ => AppResources.ChallengeDetail_ParticipantRevoked
        };
        StateIcon = State switch
        {
            ChallengeParticipantState.Active => Met ? Icons.StatusDone : Icons.StatusTodo,
            ChallengeParticipantState.Invited => Icons.Schedule,
            _ => Icons.Archive
        };
        var culture = CultureInfo.CurrentCulture;
        var spokenName = IsOrganizer
            ? string.Format(culture, AppResources.ChallengeDetail_ParticipantOrganizerName, NameText)
            : NameText;
        Description = ShowProgress
            ? string.Format(culture, AppResources.ChallengeDetail_ParticipantDescriptionProgress, spokenName,
                ChallengeMessages.SpokenProgress(participant.CountedSeconds, participant.GoalMinutes), StateText.ToLower(culture))
            : string.Format(culture, AppResources.ChallengeDetail_ParticipantDescription, spokenName, StateText.ToLower(culture));
        RevokeDescription = string.Format(culture, AppResources.ChallengeDetail_RevokeDescription, DisplayName);
        Seed = AvatarView.SeedFor(participant.AccountId);
        Ring = State != ChallengeParticipantState.Active ? AvatarRing.None : Met ? AvatarRing.Met : AvatarRing.Pending;
        PercentText = ShowProgress ? ChallengeMessages.PercentText(Progress) : string.Empty;
        StatusLine = State == ChallengeParticipantState.Active && !Met && ShowProgress ? ProgressText : StateText;
    }

    public Guid? AccountId { get; }
    /// <summary>Semilla del color del avatar (Id público; vacía si la cuenta ya no existe).</summary>
    public string Seed { get; }
    /// <summary>Borde del avatar (§10): Accent si cumplió, discontinuo si está pendiente; sin borde si no participa ya.</summary>
    public AvatarRing Ring { get; }
    /// <summary>«71 %» de su meta (vacío sin meta o si ya no participa).</summary>
    public string PercentText { get; }
    public bool HasPercent => PercentText.Length > 0;
    /// <summary>«Cumplida», «170 de 240 min» o el estado («Ha abandonado»…). Acompaña siempre al borde del avatar.</summary>
    public string StatusLine { get; }
    /// <summary>«Cumplida · Organiza» (el estado y, si organiza, su rol).</summary>
    public string DetailLine => HasRole ? StatusLine + AppResources.Common_Separator + RoleText : StatusLine;
    public ChallengeParticipantState State { get; }
    public bool IsMe { get; }
    public bool IsOrganizer { get; }
    public bool Met { get; }
    public string DisplayName { get; }
    /// <summary>«Ana» o «Ana (tú)».</summary>
    public string NameText { get; }
    /// <summary>«Organiza» o vacío.</summary>
    public string RoleText { get; }
    public bool HasRole => RoleText.Length > 0;
    public bool ShowProgress { get; }
    public double Progress { get; }
    /// <summary>«45 de 90 min».</summary>
    public string ProgressText { get; }
    /// <summary>«Cumplida», «Sin cumplir», «Ha abandonado»… (con icono: no solo color).</summary>
    public string StateText { get; }
    public string StateIcon { get; }
    /// <summary>«Ana: 45 de 90 minutos, sin cumplir».</summary>
    public string Description { get; }
    public string RevokeDescription { get; }

    internal bool HasSameContent(ChallengeParticipantEntry other) =>
        AccountId == other.AccountId && Description == other.Description && RoleText == other.RoleText;
}
