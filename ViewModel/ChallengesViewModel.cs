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
/// ViewModel de <c>ChallengesPage</c> («Retos»): reto destacado, invitaciones (aceptar o rechazar aquí), retos en curso y
/// terminados; en la ventana Expandida, lista y detalle con el reto elegido en el panel. Necesita cuenta y servidor;
/// sin sesión, explica que hace falta una cuenta y lleva a «Cuenta».
/// <para>
/// Al aparecer enseña la caché del servicio si la hay, sincroniza las contribuciones
/// (<see cref="IChallengesService.SyncContributionsAsync"/>) y después pide la lista al servidor (forzando: así aparecen
/// las invitaciones nuevas). Sin conexión muestra la caché con el aviso de datos antiguos. Mientras la página está visible escucha <see cref="IAuthenticatedApiCaller.AccountChanged"/> y
/// <see cref="IChallengesService.ContributionsSynced"/>; ambos pueden llegar desde cualquier hilo y se pasan al contexto
/// de la UI capturado en <see cref="InitializeAsync"/>.
/// </para>
/// </summary>
public sealed class ChallengesViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Retos» de Mi perfil, solo con sesión).</summary>
    public const string Route = "retos";
    public static string LoadingDescription => AppResources.Challenges_Loading;
    public static string NavigationFailedMessage => AppResources.Challenges_NavigationFailed;

    private readonly IChallengesService _challenges;
    private readonly IAuthenticatedApiCaller _account;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<ChallengesViewModel> _logger;
    private readonly IDialogService? _dialogs;
    private readonly TimeProvider _time;
    private bool _isSplitView;
    private Guid? _selectedId;
    private ChallengeSpotlight? _hero;
    private ChallengeSpotlight? _selected;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _backgroundTask = Task.CompletedTask;
    private Task _refreshTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _reloadWhenIdle;
    private bool _attempted;
    private bool _isRefreshing;
    private Guid? _shownAccountId;
    private ChallengesOverview? _overview;
    private bool _requiresSignIn;
    private string _signInMessage = ChallengeMessages.NotSignedInMessage;
    private string? _staleNotice;

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }
    /// <summary>Pestañas superiores de Juntos (solo se ven en escritorio).</summary>
    public TogetherTabsModel TogetherTabs { get; }

    /// <param name="time">Reloj y zona horaria de las fechas mostradas; por defecto, los del sistema.</param>
    /// <param name="dialogs">Meta al aceptar y confirmación al rechazar desde la lista; sin él (tests) no se responde aquí.</param>
    public ChallengesViewModel(IChallengesService challenges, IAuthenticatedApiCaller account, INavigationService navigation,
        IAccessibilityAnnouncer announcer, ILogger<ChallengesViewModel> logger, TimeProvider? time = null,
        UserAvatarModel? currentUser = null, IDialogService? dialogs = null)
    {
        CurrentUser = currentUser;
        TogetherTabs = new TogetherTabsModel(navigation, Route, OnTabNavigationErrorAsync);
        _challenges = challenges;
        _account = account;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _dialogs = dialogs;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(LoadAsync), OnUnexpectedErrorAsync,
            () => !IsBusy && !RequiresSignIn);
        CreateCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(CreateChallengeViewModel.Route), OnNavigationErrorAsync,
            () => ShowContent && !IsOffline);
        OpenChallengeCommand = new AsyncRelayCommand<ChallengeEntry>(OpenChallengeAsync, OnNavigationErrorAsync);
        OpenSelectedCommand = new AsyncRelayCommand(() => NavigateToDetailAsync(_selectedId), OnNavigationErrorAsync);
        AcceptInvitationCommand = new AsyncRelayCommand<ChallengeEntry>(AcceptInvitationAsync, OnUnexpectedErrorAsync);
        DeclineInvitationCommand = new AsyncRelayCommand<ChallengeEntry>(DeclineInvitationAsync, OnUnexpectedErrorAsync);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnNavigationErrorAsync);
    }

    /// <summary>Secciones en este orden y solo las que tienen retos: invitaciones, en curso y terminados.</summary>
    public ObservableCollection<ChallengeGroup> Groups { get; } = [];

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
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == ChallengeMessages.SessionExpiredMessage;

    /// <summary>Contenido (botón «Nuevo reto», lista): tras el primer intento de carga y con sesión.</summary>
    public bool ShowContent => _attempted && !RequiresSignIn;

    /// <summary>No se ha podido cargar y no hay copia anterior.</summary>
    public bool ShowUnknown => ShowContent && _overview is null && !IsBusy;

    /// <summary>Indicador de la carga inicial (el de «tirar para actualizar» es aparte).</summary>
    public bool ShowBusyIndicator => IsBusy && !_isRefreshing;

    /// <summary>Lista cargada sin ningún reto.</summary>
    public override bool IsEmpty => ShowContent && _overview is { IsEmpty: true };

    /// <summary>Invitaciones pendientes de responder en la lista mostrada.</summary>
    public int PendingInvitationCount => _overview?.PendingInvitationCount ?? 0;

    /// <summary>«Mostrando los datos de las 18:30; pueden no estar actualizados.» si la lista viene de la caché tras un fallo.</summary>
    public string? StaleNotice
    {
        get => _staleNotice;
        private set
        {
            if (!SetProperty(ref _staleNotice, value)) return;
            OnPropertyChanged(nameof(HasStaleNotice));
            OnPropertyChanged(nameof(IsOffline));
            OnPropertyChanged(nameof(CanRespondToInvitations));
            CreateCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Aceptar y Rechazar habilitados (sin otra operación en curso y con conexión).</summary>
    public bool CanRespondToInvitations => !IsBusy && !IsOffline;

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    /// <summary>
    /// Sin conexión (lista de la caché tras un fallo de red): crear, aceptar y rechazar se deshabilitan y lo dicen (§12).
    /// </summary>
    public bool IsOffline => HasStaleNotice;

    /// <summary>
    /// Reto destacado arriba de la lista (§11): el primero en curso, con las caras del grupo si su detalle ya está en la
    /// caché en memoria (sin peticiones nuevas). Null si no hay retos en curso.
    /// </summary>
    public ChallengeSpotlight? Hero
    {
        get => _hero;
        private set { if (SetProperty(ref _hero, value)) OnPropertyChanged(nameof(HasHero)); }
    }

    public bool HasHero => Hero is not null;

    /// <summary>Ventana Expandida: lista a la izquierda y el reto elegido en el panel (lista y detalle, §9).</summary>
    public bool IsSplitView => _isSplitView;

    /// <summary>Reto elegido en lista y detalle (resumen con las caras si están en caché y «Abrir detalle»).</summary>
    public ChallengeSpotlight? Selected
    {
        get => _selected;
        private set { if (SetProperty(ref _selected, value)) OnPropertyChanged(nameof(HasSelected)); }
    }

    public bool HasSelected => Selected is not null;

    /// <summary>
    /// Estado del <c>RefreshView</c>. Si la vista lo pone a true (el usuario tira hacia abajo), se sincroniza y se vuelve
    /// a pedir la lista al servidor; vuelve a false al terminar.
    /// </summary>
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

    /// <summary>Sincroniza las contribuciones y vuelve a pedir la lista al servidor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Abre «Nuevo reto».</summary>
    public AsyncRelayCommand CreateCommand { get; }
    /// <summary>Fila tocada: en lista y detalle la elige; si no, abre su detalle.</summary>
    public AsyncRelayCommand<ChallengeEntry> OpenChallengeCommand { get; }
    /// <summary>«Abrir detalle» del reto elegido (panel de escritorio).</summary>
    public AsyncRelayCommand OpenSelectedCommand { get; }
    /// <summary>Pide la meta (explicando qué se comparte) y acepta la invitación de la fila.</summary>
    public AsyncRelayCommand<ChallengeEntry> AcceptInvitationCommand { get; }
    /// <summary>Confirma y rechaza la invitación de la fila.</summary>
    public AsyncRelayCommand<ChallengeEntry> DeclineInvitationCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }

    /// <summary>La página pasa el ancho de la ventana: en Expandida, lista y detalle.</summary>
    public void SetWindowWidth(double width)
    {
        var split = AdaptiveBreakpoints.FromWidth(width) == WindowSizeClass.Expanded;
        if (split == _isSplitView) return;
        _isSplitView = split;
        OnPropertyChanged(nameof(IsSplitView));
        UpdateSelection();
    }

    /// <summary>Al aparecer: escucha la cuenta y las sincronizaciones, sincroniza y carga la lista.</summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _account.AccountChanged -= OnAccountChanged;
        _account.AccountChanged += OnAccountChanged;
        _challenges.ContributionsSynced -= OnContributionsSynced;
        _challenges.ContributionsSynced += OnContributionsSynced;
        if (_attempted && _account.CurrentAccountId != _shownAccountId) ResetForAccountChange();
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return Task.CompletedTask;
        }
        return RunAsync(LoadAsync);
    }

    /// <summary>Al salir: deja de escuchar los eventos y cancela la carga en curso (su resultado no se aplica).</summary>
    public void Suspend()
    {
        _isVisible = false;
        _reloadWhenIdle = false;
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

    private void Post(Action<ChallengesViewModel> action)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) action(this);
        else context.Post(state => action((ChallengesViewModel)state!), this);
    }

    private void HandleAccountChanged()
    {
        if (!_isVisible) return;
        var message = RequiresSignIn ? SignInMessage : ChallengeMessages.SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            _reloadWhenIdle = false;
            ShowSignInRequired(message);
            return;
        }
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return;
        }
        _backgroundTask = RunAsync(LoadAsync);
    }

    /// <summary>La caché del servicio ya tiene los minutos nuevos: se vuelve a leer sin red.</summary>
    private void HandleContributionsSynced()
    {
        // Con una carga en curso no hace falta: la lista se pide después de sincronizar.
        if (!_isVisible || RequiresSignIn || !_attempted || IsBusy) return;
        _backgroundTask = RunAsync(ReadCacheAsync);
    }

    private async Task RefreshFromViewAsync()
    {
        if (IsBusy || RequiresSignIn)
        {
            if (IsBusy && !RequiresSignIn) _reloadWhenIdle = true;
            IsRefreshing = false;
            return;
        }
        await RunAsync(LoadAsync);
    }

    /// <summary>Ejecuta una carga con su propio token (lo cancelan <see cref="Suspend"/> y los cambios de cuenta). Nunca lanza.</summary>
    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (IsBusy) return;
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        SetBusy(true);
        try
        {
            await operation(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Carga de los retos cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en la pantalla de retos.");
            if (!cts.IsCancellationRequested) ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            SetBusy(false);
            IsRefreshing = false;
        }

        if (_reloadWhenIdle && _isVisible)
        {
            _reloadWhenIdle = false;
            await RunAsync(LoadAsync);
        }
    }

    /// <summary>
    /// Enseña la caché del servicio si la hay, sincroniza las contribuciones y pide la lista al servidor (siempre: la
    /// caché de 10 minutos de la sincronización no sirve para ver invitaciones nuevas). Si la consulta falla y queda una
    /// lista anterior, se muestra con el aviso de datos antiguos y el motivo.
    /// </summary>
    private async Task LoadAsync(CancellationToken token)
    {
        var generation = _generation;
        ErrorMessage = null;
        ShowCachedOverview();
        var sync = await _challenges.SyncContributionsAsync(token);
        if (IsStale(generation, token) || HandleAccountFailure(sync)) return;
        var result = await _challenges.GetChallengesAsync(forceRefresh: true, token);
        if (IsStale(generation, token) || HandleAccountFailure(result)) return;
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();
        if (result.Value is { } overview) ApplyOverview(overview);

        if (!result.IsSuccess)
        {
            ErrorMessage = ChallengeMessages.DescribeFailure(result);
            StaleNotice = _overview is { } shown ? SharingMessages.BuildStaleNotice(shown.RetrievedAtUtc, _time) : null;
        }
        else if (result.Value!.IsFromCache && !sync.IsSuccess && ChallengeMessages.IsConnectivityFailure(sync.Status))
        {
            ErrorMessage = ChallengeMessages.DescribeFailure(sync);
            StaleNotice = SharingMessages.BuildStaleNotice(result.Value.RetrievedAtUtc, _time);
        }
        else
        {
            StaleNotice = null;
        }
        if (HasError) _announcer.Announce(ErrorMessage!);
    }

    /// <summary>Muestra al momento la lista en caché del servicio (sin red) mientras se pide la actualizada.</summary>
    private void ShowCachedOverview()
    {
        if (_challenges.GetCachedChallenges() is not { } cached) return;
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();
        ApplyOverview(cached);
    }

    /// <summary>Tras una sincronización: lee la lista de la caché (sin forzar) y la aplica si sigue siendo de esta cuenta.</summary>
    private async Task ReadCacheAsync(CancellationToken token)
    {
        var generation = _generation;
        var result = await _challenges.GetChallengesAsync(forceRefresh: false, token);
        if (IsStale(generation, token) || HandleAccountFailure(result)) return;
        if (result.Value is { } overview) ApplyOverview(overview);
    }

    private void ApplyOverview(ChallengesOverview overview)
    {
        _overview = overview;
        var now = _time.GetUtcNow();
        var zone = _time.LocalTimeZone;
        var groups = new List<ChallengeGroup>(3);
        AddGroup(groups, ChallengeGroupKind.Invitations, overview.Invitations, now, zone);
        AddGroup(groups, ChallengeGroupKind.InProgress, overview.InProgress, now, zone);
        AddGroup(groups, ChallengeGroupKind.Finished, overview.Finished, now, zone);
        ReplaceGroups(groups);
        Hero = PickHero(overview) is { } hero ? BuildSpotlight(hero, FindEntry(hero.Id)) : null;
        UpdateSelection();
        NotifyState();
    }

    /// <summary>El reto destacado: el primero en marcha en el que participo; si no, el primero en curso.</summary>
    private static ChallengeSummary? PickHero(ChallengesOverview overview) =>
        overview.InProgress.FirstOrDefault(c => c.Status == ChallengeStatus.Active && c.MyState == ChallengeParticipantState.Active)
        ?? overview.InProgress.FirstOrDefault();

    /// <summary>Caras del reto: solo si su detalle ya está en la caché en memoria (nunca se pide uno nuevo).</summary>
    private ChallengeSpotlight? BuildSpotlight(ChallengeSummary summary, ChallengeEntry? entry)
    {
        if (entry is null) return null;
        var participants = _challenges.GetCachedChallenge(summary.Id) is { } detail
            ? ChallengeMessages.OrderParticipants(detail.ActiveParticipants).Select(p => new ChallengeParticipantEntry(p)).ToArray()
            : [];
        return new ChallengeSpotlight(entry, participants);
    }

    private ChallengeEntry? FindEntry(Guid id) => Groups.SelectMany(g => g).FirstOrDefault(e => e.Id == id);

    private ChallengeSummary? FindSummary(Guid id) => _overview is not { } overview
        ? null
        : overview.Invitations.Concat(overview.InProgress).Concat(overview.Finished).FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Lista y detalle: conserva el reto elegido si sigue en la lista; si no, elige el destacado o el primero. El borde de
    /// elegido solo se ve en Expandida.
    /// </summary>
    private void UpdateSelection()
    {
        var entries = Groups.SelectMany(g => g).ToList();
        if (_selectedId is not { } id || entries.All(e => e.Id != id))
            _selectedId = Hero?.Entry.Id ?? entries.FirstOrDefault()?.Id;
        foreach (var entry in entries) entry.IsSelected = _isSplitView && entry.Id == _selectedId;
        Selected = _isSplitView && _selectedId is { } selected && FindSummary(selected) is { } summary
            ? BuildSpotlight(summary, FindEntry(selected))
            : null;
    }

    private static void AddGroup(List<ChallengeGroup> groups, ChallengeGroupKind kind, IReadOnlyList<ChallengeSummary> items,
        DateTimeOffset now, TimeZoneInfo localZone)
    {
        if (items.Count > 0) groups.Add(new ChallengeGroup(kind, items.Select(c => new ChallengeEntry(c, now, localZone))));
    }

    /// <summary>Sustituye solo los grupos que cambian (un Reset hace saltar la lista al principio).</summary>
    private void ReplaceGroups(List<ChallengeGroup> groups)
    {
        if (groups.Count != Groups.Count || groups.Where((g, i) => g.Kind != Groups[i].Kind).Any())
        {
            Groups.Clear();
            foreach (var group in groups) Groups.Add(group);
            return;
        }
        for (var i = 0; i < groups.Count; i++)
        {
            if (!groups[i].HasSameEntries(Groups[i])) Groups[i] = groups[i];
        }
    }

    private Task OpenChallengeAsync(ChallengeEntry? entry)
    {
        if (entry is null || !ShowContent) return Task.CompletedTask;
        if (!_isSplitView) return NavigateToDetailAsync(entry.Id);
        _selectedId = entry.Id;
        UpdateSelection();
        return Task.CompletedTask;
    }

    private Task NavigateToDetailAsync(Guid? id) =>
        id is { } challengeId && ShowContent
            ? _navigation.GoToAsync(ChallengeDetailViewModel.Route, ChallengeDetailViewModel.BuildParameters(challengeId))
            : Task.CompletedTask;

    private async Task AcceptInvitationAsync(ChallengeEntry? entry)
    {
        if (entry is not { IsInvitation: true } || _dialogs is null || !CanRespondToInvitations) return;
        var generation = _generation;
        var goal = await ChallengeGoalPrompt.AskToAcceptAsync(_dialogs, entry.Title);
        if (goal is null || !CanStillRespond(generation, entry)) return;
        await RespondAsync(async token => await _challenges.AcceptAsync(entry.Id, goal.Value, token),
            AppResources.ChallengeDetail_AcceptFailedTitle, AppResources.ChallengeDetail_AcceptedAnnouncement);
    }

    private async Task DeclineInvitationAsync(ChallengeEntry? entry)
    {
        if (entry is not { IsInvitation: true } || _dialogs is null || !CanRespondToInvitations) return;
        var generation = _generation;
        var message = string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeDetail_DeclineMessage, entry.Title);
        if (!await _dialogs.ConfirmAsync(AppResources.ChallengeDetail_DeclineTitle, message,
                AppResources.ChallengeDetail_DeclineAction, AppResources.Common_Cancel) || !CanStillRespond(generation, entry))
            return;
        await RespondAsync(token => _challenges.DeclineAsync(entry.Id, token),
            AppResources.ChallengeDetail_DeclineFailedTitle, AppResources.ChallengeDetail_DeclinedAnnouncement);
    }

    /// <summary>
    /// Tras el diálogo: la cuenta no ha cambiado, la página sigue con contenido y conexión, no hay otra operación y la
    /// invitación sigue en la lista.
    /// </summary>
    private bool CanStillRespond(int generation, ChallengeEntry entry) =>
        generation == _generation && _isVisible && ShowContent && CanRespondToInvitations &&
        FindEntry(entry.Id) is { IsInvitation: true };

    /// <summary>
    /// Responde a una invitación y vuelve a leer la lista de la caché (el servicio ya la ha actualizado). Los fallos se
    /// muestran en una alerta; un 404 también recarga la lista (el reto ya no está).
    /// </summary>
    private Task RespondAsync(Func<CancellationToken, Task<ChallengesResult>> call, string failureTitle, string announcement) =>
        RunAsync(async token =>
        {
            var generation = _generation;
            var result = await call(token);
            if (IsStale(generation, token) || HandleAccountFailure(result)) return;
            if (result.IsSuccess) _announcer.Announce(announcement);
            else
            {
                var message = result.Status == ChallengesResultStatus.ValidationFailed
                    ? ChallengeMessages.FieldError(result, ChallengeFields.GoalMinutes) ?? CommonMessages.CheckDataMessage
                    : ChallengeMessages.DescribeFailure(result);
                await _dialogs!.ShowAlertAsync(failureTitle, message);
                if (result.Status != ChallengesResultStatus.NotFound) return;
            }
            await ReadCacheAsync(token);
        });

    /// <summary>Sin sesión o caducada: se pide entrar. Cuenta cambiada: se descarta y se recarga al acabar.</summary>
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
                ResetForAccountChange();
                _reloadWhenIdle = true;
                return true;
            default:
                return false;
        }
    }

    private bool IsStale(int generation, CancellationToken token) => token.IsCancellationRequested || generation != _generation;

    private void ResetForAccountChange()
    {
        _generation++;
        _shownAccountId = null;
        _overview = null;
        _selectedId = null;
        Groups.Clear();
        Hero = null;
        Selected = null;
        StaleNotice = null;
        ErrorMessage = null;
        _attempted = false;
        RequiresSignIn = false;
        NotifyState();
    }

    private void ShowSignInRequired(string message)
    {
        SignInMessage = message;
        _attempted = true;
        RequiresSignIn = true;
        NotifyState();
    }

    private void MarkAttempted()
    {
        if (_attempted) return;
        _attempted = true;
        NotifyState();
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(ShowBusyIndicator));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(CanRespondToInvitations));
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(PendingInvitationCount));
        NotifyEmptyChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        CreateCommand.NotifyCanExecuteChanged();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la pantalla de retos.");
        ErrorMessage = CommonMessages.UnexpectedErrorMessage;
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
        _logger.LogWarning(ex, "No se pudo navegar desde la pantalla de retos.");
        ErrorMessage = NavigationFailedMessage;
        return Task.CompletedTask;
    }
}

public enum ChallengeGroupKind
{
    Invitations,
    InProgress,
    Finished
}

/// <summary>Fila de la lista «Retos».</summary>
public sealed class ChallengeEntry : ObservableObject
{
    private bool _isSelected;

    public ChallengeEntry(ChallengeSummary summary, DateTimeOffset now, TimeZoneInfo localZone)
    {
        Id = summary.Id;
        Title = summary.Title;
        StatusText = ChallengeMessages.StatusText(summary);
        StatusIcon = ChallengeMessages.StatusIcon(summary);
        PeriodText = ChallengeMessages.FormatPeriod(summary.StartUtc, summary.EndUtc,
            ChallengeMessages.ResolveZone(summary.TimeZoneId, localZone));
        IsInvitation = summary.IsInvitation;
        ShowProgress = summary.MyState == ChallengeParticipantState.Active && summary.MyGoalMinutes is not null;
        Progress = summary.MyProgress;
        ProgressText = ShowProgress
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_YouProgress,
                ChallengeMessages.ProgressText(summary.MySeconds, summary.MyGoalMinutes))
            : string.Empty;
        MetText = summary.Status == ChallengeStatus.Cancelled || summary.IsInvitation
            ? string.Empty
            : ChallengeMessages.MetText(summary.MetCount, summary.ActiveCount);
        OrganizerText = summary.IsInvitation && !string.IsNullOrWhiteSpace(summary.OrganizerName)
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_InvitedBy, summary.OrganizerName.Trim())
            : string.Empty;
        TimeText = ChallengeMessages.TimeRemainingText(summary, now);
        EarnedBadge = summary.EarnedBadge;
        ActiveCount = summary.ActiveCount;
        MetCount = summary.MetCount;
        ShowSegments = summary.IsInProgress && summary.Status != ChallengeStatus.Cancelled && summary.ActiveCount > 0;
        AcceptDescription = string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_AcceptDescription, Title);
        DeclineDescription = string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_DeclineDescription, Title);
        Description = BuildDescription(summary);
    }

    /// <summary>« · Tú: 45 de 90 min» detrás de «3 de 4 han cumplido» en el Hero (vacío sin meta).</summary>
    public string ProgressSuffix => ShowProgress ? AppResources.Common_Separator + ProgressText : string.Empty;
    /// <summary>«Aceptar el reto «Semana de repaso»».</summary>
    public string AcceptDescription { get; }
    /// <summary>«Rechazar el reto «Semana de repaso»».</summary>
    public string DeclineDescription { get; }

    public Guid Id { get; }
    /// <summary>Segmentos de la barra del grupo (§10): uno por participante activo.</summary>
    public int ActiveCount { get; }
    /// <summary>Segmentos hechos: quienes han cumplido.</summary>
    public int MetCount { get; }
    /// <summary>Barra segmentada en los retos en curso (no en invitaciones ni terminados).</summary>
    public bool ShowSegments { get; }

    /// <summary>Elegido en lista y detalle (borde de 2 Brand, §9). Solo en la ventana Expandida.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
    public string Title { get; }
    /// <summary>«En curso», «Resultado provisional», «Conseguido»…</summary>
    public string StatusText { get; }
    public string StatusIcon { get; }
    /// <summary>«Del 24 al 30 de noviembre» (en la zona del reto).</summary>
    public string PeriodText { get; }
    public bool IsInvitation { get; }
    /// <summary>Participa con meta: se muestra su progreso.</summary>
    public bool ShowProgress { get; }
    public double Progress { get; }
    /// <summary>«Tú: 45 de 90 min».</summary>
    public string ProgressText { get; }
    /// <summary>«2 de 3 han cumplido» (vacío en invitaciones y cancelados).</summary>
    public string MetText { get; }
    public bool HasMetText => MetText.Length > 0;
    /// <summary>«Te invita Ana» en las invitaciones.</summary>
    public string OrganizerText { get; }
    public bool HasOrganizerText => OrganizerText.Length > 0;
    /// <summary>«Empieza en 2 días», «Quedan 5 h»…</summary>
    public string TimeText { get; }
    public bool HasTimeText => TimeText.Length > 0;
    /// <summary>«2 de 3 han cumplido · Quedan 5 h» (las partes que haya).</summary>
    public string FooterText => string.Join(AppResources.Common_Separator, new[] { MetText, TimeText }.Where(t => t.Length > 0));
    public bool HasFooterText => FooterText.Length > 0;
    /// <summary>Distintivo «Reto conseguido».</summary>
    public bool EarnedBadge { get; }
    /// <summary>Descripción única de la fila para lectores de pantalla.</summary>
    public string Description { get; }

    internal bool HasSameContent(ChallengeEntry other) => Id == other.Id && Description == other.Description;

    private string BuildDescription(ChallengeSummary summary)
    {
        var parts = new List<string> { Title, StatusText, PeriodText };
        if (HasOrganizerText) parts.Add(OrganizerText);
        var culture = CultureInfo.CurrentCulture;
        if (ShowProgress)
            parts.Add(string.Format(culture, AppResources.Challenges_YouProgress,
                ChallengeMessages.SpokenProgress(summary.MySeconds, summary.MyGoalMinutes)));
        if (HasMetText) parts.Add(MetText);
        if (HasTimeText) parts.Add(TimeText);
        if (EarnedBadge) parts.Add(string.Format(culture, AppResources.Challenges_BadgeDescription, ChallengeMessages.BadgeText));
        return string.Join(". ", parts) + ".";
    }
}

/// <summary>
/// Reto destacado (Hero de la lista en móvil) o elegido (panel de escritorio): la fila y, si su detalle ya estaba en la
/// caché en memoria, las caras del grupo con su porcentaje (la propia persona primero y el resto por nombre).
/// </summary>
public sealed class ChallengeSpotlight(ChallengeEntry entry, IReadOnlyList<ChallengeParticipantEntry> participants)
{
    public ChallengeEntry Entry { get; } = entry;
    public IReadOnlyList<ChallengeParticipantEntry> Participants { get; } = participants;
    public bool HasParticipants => Participants.Count > 0;
}

/// <summary>Grupo de la <c>CollectionView</c> agrupada de «Retos».</summary>
public sealed class ChallengeGroup(ChallengeGroupKind kind, IEnumerable<ChallengeEntry> entries) : List<ChallengeEntry>(entries)
{
    public ChallengeGroupKind Kind { get; } = kind;

    public string Title => Kind switch
    {
        ChallengeGroupKind.Invitations => AppResources.Challenges_GroupInvitations,
        ChallengeGroupKind.InProgress => AppResources.ChallengeMessages_ActiveStatus,
        _ => AppResources.Challenges_GroupFinished
    };

    /// <summary>«2 invitaciones · acepta o rechaza», «1 reto», «3 retos».</summary>
    public string Summary => Kind switch
    {
        ChallengeGroupKind.Invitations => Count == 1
            ? AppResources.Challenges_GroupInvitationsSummary_One
            : string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_GroupInvitationsSummary_Other, Count),
        _ => Count == 1
            ? AppResources.Challenges_GroupChallenges_One
            : string.Format(CultureInfo.CurrentCulture, AppResources.Challenges_GroupChallenges_Other, Count)
    };

    /// <summary>Lo mismo para lectores de pantalla, sin «·».</summary>
    public string Description => $"{Title}: {Summary.Replace(" · ", ", ", StringComparison.Ordinal)}";

    internal bool HasSameEntries(ChallengeGroup other) =>
        Kind == other.Kind && Count == other.Count && this.Zip(other).All(pair => pair.First.HasSameContent(pair.Second));
}
