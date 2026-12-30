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
/// ViewModel de <c>ActivityPage</c> («Actividad»): logros y metas semanales compartidos por la cuenta y sus amistades,
/// paginados, con reacciones. Necesita cuenta y servidor; sin conexión muestra la última copia en memoria con un aviso.
/// <para>
/// Una carga a la vez (primera página, actualizar o siguiente página); si la página desaparece, se cancela y su resultado
/// no se aplica. Cada elemento es un <see cref="ActivityEntry"/> observable: una reacción actualiza solo sus recuentos y
/// solo admite una reacción en vuelo por publicación. Mientras la página está visible escucha
/// <see cref="IAuthenticatedApiCaller.AccountChanged"/> y <see cref="ISharingService.ActivityChanged"/> (desde cualquier
/// hilo, se pasan al contexto de la UI).
/// </para>
/// </summary>
public sealed class ActivityViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Actividad» de Mi perfil, solo con sesión).</summary>
    public const string Route = "actividad";

    public static string LoadingDescription => AppResources.Activity_Loading;
    public static string LoadMoreFailedMessage => AppResources.Activity_LoadMoreFailed;
    public static string RetractTitle => AppResources.Activity_RetractTitle;
    public static string RetractAccept => AppResources.Activity_Retract;
    public static string RetractFailedTitle => AppResources.Activity_RetractFailedTitle;
    public static string ReactFailedTitle => AppResources.Activity_ReactFailedTitle;
    public static string PostGoneTitle => AppResources.Activity_PostGoneTitle;
    public static string RetractedAnnouncement => AppResources.Activity_RetractedAnnouncement;

    private readonly ISharingService _sharing;
    private readonly IAuthenticatedApiCaller _account;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<ActivityViewModel> _logger;
    private readonly TimeProvider _time;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _eventTask = Task.CompletedTask;
    private Task _refreshTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _reloadWhenIdle;
    private bool _attempted;
    private bool _pageLoaded;
    private bool _isRefreshing;
    private bool _isLoadingMore;
    private string? _nextCursor;
    private Guid? _shownAccountId;
    private bool _requiresSignIn;
    private string _signInMessage = SharingMessages.NotSignedInMessage;
    private string? _staleNotice;
    private string? _loadMoreError;

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }
    /// <summary>Pestañas superiores de Juntos (solo se ven en escritorio).</summary>
    public TogetherTabsModel TogetherTabs { get; }

    /// <param name="time">Reloj y zona horaria de las fechas relativas; por defecto, los del sistema.</param>
    public ActivityViewModel(ISharingService sharing, IAuthenticatedApiCaller account, IDialogService dialogs,
        INavigationService navigation, IAccessibilityAnnouncer announcer, ILogger<ActivityViewModel> logger,
        TimeProvider? time = null,
        UserAvatarModel? currentUser = null)
    {
        CurrentUser = currentUser;
        TogetherTabs = new TogetherTabsModel(navigation, Route, OnTabNavigationErrorAsync);
        _sharing = sharing;
        _account = account;
        _dialogs = dialogs;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(LoadFirstPageAsync), OnUnexpectedErrorAsync,
            () => !IsBusy && !RequiresSignIn);
        LoadMoreCommand = new AsyncRelayCommand(() => LoadMoreAsync(retry: false), OnUnexpectedErrorAsync);
        RetryLoadMoreCommand = new AsyncRelayCommand(() => LoadMoreAsync(retry: true), OnUnexpectedErrorAsync);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnNavigationErrorAsync);
        OpenFriendsCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(AppRoutes.Friends), OnNavigationErrorAsync);
        OpenAuthorCommand = new AsyncRelayCommand<ActivityEntry>(OpenAuthorAsync, OnNavigationErrorAsync);
    }

    // ===================== Estado =====================

    /// <summary>Publicaciones cargadas (todas las páginas pedidas), de la más reciente a la más antigua.</summary>
    public ObservableCollection<ActivityEntry> Items { get; } = [];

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
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == SharingMessages.SessionExpiredMessage;

    /// <summary>Tras el primer intento de carga y con sesión.</summary>
    public bool ShowContent => _attempted && !RequiresSignIn;

    /// <summary>Indicador de la carga inicial (sin nada que mostrar todavía); el de «tirar para actualizar» es aparte.</summary>
    public bool ShowBusyIndicator => IsBusy && !_isRefreshing && !_isLoadingMore && Items.Count == 0;

    /// <summary>
    /// Estado del <c>RefreshView</c>. Si la vista lo pone a true (el usuario tira hacia abajo), se vuelve a pedir la
    /// primera página (<see cref="WhenRefreshHandledAsync"/>); vuelve a false al terminar.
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

    /// <summary>Se está pidiendo la siguiente página (indicador al pie de la lista).</summary>
    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set { if (SetProperty(ref _isLoadingMore, value)) OnPropertyChanged(nameof(ShowBusyIndicator)); }
    }

    /// <summary>Hay más páginas en el servidor.</summary>
    public bool HasMore => _nextCursor is not null;

    /// <summary>Fallo al pedir la siguiente página: se muestra al pie con «Reintentar» y se deja de pedir sola.</summary>
    public string? LoadMoreError
    {
        get => _loadMoreError;
        private set { if (SetProperty(ref _loadMoreError, value)) OnPropertyChanged(nameof(HasLoadMoreError)); }
    }

    public bool HasLoadMoreError => !string.IsNullOrEmpty(LoadMoreError);

    /// <summary>Actividad consultada y sin publicaciones.</summary>
    public override bool IsEmpty => ShowContent && _pageLoaded && Items.Count == 0;

    /// <summary>No se ha podido consultar y no hay copia anterior.</summary>
    public bool ShowUnknown => ShowContent && !_pageLoaded && !IsBusy;

    /// <summary>«Datos de las 18:30. Puede que no estén actualizados.» si la actividad viene de la caché.</summary>
    public string? StaleNotice
    {
        get => _staleNotice;
        private set
        {
            if (!SetProperty(ref _staleNotice, value)) return;
            OnPropertyChanged(nameof(HasStaleNotice));
            OnPropertyChanged(nameof(CanUseNetwork));
        }
    }

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    /// <summary>Reaccionar y retirar necesitan red: sin el aviso de datos en caché (§12: se deshabilitan y se dice).</summary>
    public bool CanUseNetwork => ShowContent && !HasStaleNotice;

    // ===================== Comandos =====================

    /// <summary>Vuelve a pedir la primera página (botón «Actualizar» y «Reintentar»).</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Siguiente página al acercarse al final (<c>RemainingItemsThresholdReachedCommand</c>); no repite tras un fallo.</summary>
    public AsyncRelayCommand LoadMoreCommand { get; }
    /// <summary>«Reintentar» del pie tras un fallo al pedir la siguiente página.</summary>
    public AsyncRelayCommand RetryLoadMoreCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }
    /// <summary>Estado vacío: lleva a «Amigos» para añadir amistades.</summary>
    public AsyncRelayCommand OpenFriendsCommand { get; }
    /// <summary>Abre el perfil del autor de una publicación ajena.</summary>
    public AsyncRelayCommand<ActivityEntry> OpenAuthorCommand { get; }

    // ===================== Ciclo de vida =====================

    /// <summary>Al aparecer la página: escucha la cuenta y la actividad y carga la primera página.</summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _account.AccountChanged -= OnAccountChanged;
        _account.AccountChanged += OnAccountChanged;
        _sharing.ActivityChanged -= OnActivityChanged;
        _sharing.ActivityChanged += OnActivityChanged;
        if (_attempted && _account.CurrentAccountId != _shownAccountId) ResetForAccountChange();
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return Task.CompletedTask;
        }
        return RunAsync(LoadFirstPageAsync);
    }

    /// <summary>Al salir de la página: deja de escuchar los eventos y cancela la carga en curso.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _reloadWhenIdle = false;
        _account.AccountChanged -= OnAccountChanged;
        _sharing.ActivityChanged -= OnActivityChanged;
        _operationCts?.Cancel();
    }

    /// <summary>Espera a que termine la recarga lanzada por el último evento (para tests).</summary>
    internal Task WhenEventHandledAsync() => _eventTask;

    /// <summary>Espera a que termine la recarga lanzada al tirar para actualizar (para tests).</summary>
    internal Task WhenRefreshHandledAsync() => _refreshTask;

    private void OnAccountChanged(object? sender, EventArgs e) => Post(static vm => vm.HandleAccountChanged());

    private void OnActivityChanged(object? sender, EventArgs e) => Post(static vm => vm.HandleActivityChanged());

    /// <summary>Los eventos pueden llegar desde cualquier hilo: se pasan al contexto de la UI capturado al aparecer.</summary>
    private void Post(Action<ActivityViewModel> action)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) action(this);
        else context.Post(static state => { var (vm, act) = ((ActivityViewModel, Action<ActivityViewModel>))state!; act(vm); }, (this, action));
    }

    private void HandleAccountChanged()
    {
        if (!_isVisible) return;
        var message = RequiresSignIn ? SignInMessage : SharingMessages.SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            _reloadWhenIdle = false;
            ShowSignInRequired(message);
            return;
        }
        RequestReload();
    }

    /// <summary>La caché cambió sin pedirlo (retirada, amistad eliminada, bloqueo): se vuelve a pedir la primera página.</summary>
    private void HandleActivityChanged()
    {
        if (!_isVisible || RequiresSignIn) return;
        RequestReload();
    }

    private void RequestReload()
    {
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return;
        }
        _eventTask = RunAsync(LoadFirstPageAsync);
    }

    // ===================== Carga =====================

    /// <summary>
    /// Ejecuta una carga con su propio <see cref="CancellationTokenSource"/>. Nunca lanza. Si mientras tanto se pidió una
    /// recarga y la página sigue visible, la hace al final.
    /// </summary>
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
            _logger.LogDebug("Carga de la actividad cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en la pantalla de actividad.");
            if (!cts.IsCancellationRequested) ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            IsLoadingMore = false;
            SetBusy(false);
            IsRefreshing = false;
        }

        if (_reloadWhenIdle && _isVisible)
        {
            _reloadWhenIdle = false;
            await RunAsync(LoadFirstPageAsync);
        }
    }

    /// <summary>Tirar para actualizar: si ya hay una carga, se recarga al acabar y el indicador se quita.</summary>
    private async Task RefreshFromViewAsync()
    {
        if (IsBusy || RequiresSignIn)
        {
            if (IsBusy && !RequiresSignIn) _reloadWhenIdle = true;
            IsRefreshing = false;
            return;
        }
        await RunAsync(LoadFirstPageAsync);
    }

    /// <summary>Primera página; si falla, la copia en memoria del servicio (si la hay) con el aviso de datos antiguos.</summary>
    private async Task LoadFirstPageAsync(CancellationToken token)
    {
        var generation = _generation;
        ErrorMessage = null;
        LoadMoreError = null;
        var result = await _sharing.GetFeedAsync(null, token);
        if (IsStale(generation, token) || HandleAccountFailure(result)) return;
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();
        if (result.Value is { } page) ApplyPage(page);
        if (result.IsSuccess && result.Value is { IsFromCache: false })
        {
            StaleNotice = null;
            return;
        }
        StaleNotice = result.Value is { } shown && _pageLoaded ? SharingMessages.BuildStaleNotice(shown.RetrievedAtUtc, _time) : null;
        if (result.IsSuccess) return;
        ErrorMessage = SharingMessages.DescribeFailure(result);
        _announcer.Announce(ErrorMessage);
    }

    /// <summary>
    /// Siguiente página. Un cursor caducado recarga desde el principio; otro fallo se muestra al pie y el umbral de la
    /// lista deja de pedir hasta que se pulse «Reintentar» (<paramref name="retry"/>).
    /// </summary>
    private async Task LoadMoreAsync(bool retry)
    {
        if (IsBusy || !HasMore || !ShowContent || (HasLoadMoreError && !retry)) return;
        LoadMoreError = null;
        var cursor = _nextCursor;
        IsLoadingMore = true;
        await RunAsync(async token =>
        {
            var generation = _generation;
            var result = await _sharing.GetFeedAsync(cursor, token);
            if (IsStale(generation, token) || HandleAccountFailure(result)) return;
            if (result.IsSuccess && result.Value is { } page)
            {
                ApplyPage(page);
                return;
            }
            if (result.Status == SharingResultStatus.InvalidCursor)
            {
                _announcer.Announce(SharingMessages.InvalidCursorMessage);
                _reloadWhenIdle = true;
                return;
            }
            LoadMoreError = $"{LoadMoreFailedMessage} {SharingMessages.DescribeFailure(result)}";
            _announcer.Announce(LoadMoreError);
        });
    }

    /// <summary>
    /// Sincroniza <see cref="Items"/> con la página sin recrearla: conserva los elementos que siguen (solo actualiza sus
    /// reacciones), inserta los nuevos y quita los que ya no están. Así la lista no salta al principio.
    /// </summary>
    private void ApplyPage(ActivityPage page)
    {
        var wanted = page.Items;
        var wantedIds = new HashSet<Guid>(wanted.Select(i => i.PostId));
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!wantedIds.Contains(Items[i].PostId)) Items.RemoveAt(i);
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            var item = wanted[i];
            if (i < Items.Count && Items[i].PostId == item.PostId)
            {
                SyncEntry(i, item);
                continue;
            }
            var existing = IndexOf(item.PostId, i + 1);
            if (existing >= 0)
            {
                Items.Move(existing, i);
                SyncEntry(i, item);
            }
            else Items.Insert(i, CreateEntry(item));
        }
        while (Items.Count > wanted.Count) Items.RemoveAt(Items.Count - 1);
        _nextCursor = page.NextCursor;
        _pageLoaded = true;
        OnPropertyChanged(nameof(HasMore));
        NotifyState();
    }

    private void SyncEntry(int index, ActivityItem item)
    {
        var entry = Items[index];
        if (entry.Item == item) return;
        if (entry.Item with { Reactions = ReactionSummary.Empty } == item with { Reactions = ReactionSummary.Empty })
            entry.Update(item);
        else Items[index] = CreateEntry(item);
    }

    private int IndexOf(Guid postId, int start)
    {
        for (var i = start; i < Items.Count; i++)
        {
            if (Items[i].PostId == postId) return i;
        }
        return -1;
    }

    private ActivityEntry CreateEntry(ActivityItem item) =>
        new(item, SharingMessages.FormatRelative(item.CreatedAtUtc, _time), ReactAsync, RetractAsync, OnEntryErrorAsync);

    // ===================== Reacciones y retirar =====================

    /// <summary>
    /// Pone, sustituye o quita (si es la propia) la reacción. No se cancela al salir de la página: lo pulsado se guarda.
    /// La reentrada por publicación la impide <see cref="ActivityEntry.ReactCommand"/>.
    /// </summary>
    internal async Task ReactAsync(ActivityEntry entry, ReactionOption? option)
    {
        if (option is null || entry.IsOwn || !CanUseNetwork) return;
        var type = option.IsMine ? (ReactionType?)null : option.Type;
        var generation = _generation;
        var result = await _sharing.ReactAsync(entry.PostId, type);
        if (generation != _generation) return;
        switch (result.Status)
        {
            case SharingResultStatus.Success:
                if (result.Value is { } summary) entry.ApplyReactions(summary);
                _announcer.Announce(type is { } chosen
                    ? string.Format(CultureInfo.CurrentCulture, AppResources.Activity_ReactedAnnouncement, ReactionTypes.DisplayName(chosen))
                    : AppResources.Activity_ReactionRemovedAnnouncement);
                break;
            case SharingResultStatus.NotFound:
                // El servicio ya la quitó de su caché.
                Items.Remove(entry);
                NotifyState();
                await _dialogs.ShowAlertAsync(PostGoneTitle, SharingMessages.PostNotFoundMessage);
                break;
            case SharingResultStatus.AccountChanged:
                // Lo mostrado es de otra cuenta y el aviso aún no llegó (si hubiera llegado, la generación habría cambiado):
                // se vacía y se recarga con la vigente, o se pide entrar si no hay sesión.
                HandleAccountChanged();
                break;
            case SharingResultStatus.NotSignedIn:
            case SharingResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(SharingMessages.DescribeFailure(result));
                break;
            default:
                await _dialogs.ShowAlertAsync(ReactFailedTitle, SharingMessages.DescribeFailure(result));
                break;
        }
    }

    /// <summary>Retira una publicación propia tras confirmar; el servicio la quita de su caché al momento.</summary>
    internal async Task RetractAsync(ActivityEntry entry)
    {
        if (!entry.IsOwn || !CanUseNetwork) return;
        if (!await _dialogs.ConfirmAsync(RetractTitle, BuildRetractMessage(entry), RetractAccept)) return;
        if (!Items.Contains(entry) || !ShowContent) return;
        var generation = _generation;
        var result = await _sharing.RetractPostAsync(entry.Item);
        if (result.IsSuccess)
        {
            // La retirada provoca ActivityChanged y una recarga (nueva generación) que puede haber sustituido la tarjeta:
            // se quita por Id de la lista actual, sea cual sea la generación.
            var shown = Items.FirstOrDefault(i => i.PostId == entry.PostId);
            if (shown is not null) Items.Remove(shown);
            NotifyState();
            _announcer.Announce(RetractedAnnouncement);
            return;
        }
        if (generation != _generation) return;
        if (result.Status is SharingResultStatus.NotSignedIn or SharingResultStatus.SessionExpired)
        {
            ResetForAccountChange();
            ShowSignInRequired(SharingMessages.DescribeFailure(result));
            return;
        }
        await _dialogs.ShowAlertAsync(RetractFailedTitle, SharingMessages.DescribeFailure(result));
    }

    internal static string BuildRetractMessage(ActivityEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Activity_RetractMessage, entry.Title);

    private Task OpenAuthorAsync(ActivityEntry? entry)
    {
        if (entry is null || entry.IsOwn || !ShowContent) return Task.CompletedTask;
        return _navigation.GoToAsync(FriendProfileViewModel.Route,
            FriendProfileViewModel.BuildParameters(entry.Item.AuthorAccountId, entry.AuthorName));
    }

    // ===================== Estados =====================

    /// <summary>Sin sesión o caducada: se borra todo y se pide entrar. Cuenta cambiada: se recarga al acabar.</summary>
    private bool HandleAccountFailure(SharingResult result)
    {
        switch (result.Status)
        {
            case SharingResultStatus.NotSignedIn:
                ResetForAccountChange();
                ShowSignInRequired(SharingMessages.NotSignedInMessage);
                return true;
            case SharingResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(SharingMessages.SessionExpiredMessage);
                return true;
            case SharingResultStatus.AccountChanged:
                ResetForAccountChange();
                _reloadWhenIdle = true;
                return true;
            default:
                return false;
        }
    }

    private bool IsStale(int generation, CancellationToken token) =>
        token.IsCancellationRequested || generation != _generation;

    private void ResetForAccountChange()
    {
        _generation++;
        _shownAccountId = null;
        Items.Clear();
        _nextCursor = null;
        _pageLoaded = false;
        StaleNotice = null;
        ErrorMessage = null;
        LoadMoreError = null;
        _attempted = false;
        RequiresSignIn = false;
        OnPropertyChanged(nameof(HasMore));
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
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(CanUseNetwork));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(ShowBusyIndicator));
        NotifyEmptyChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private Task OnEntryErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado al reaccionar o retirar una publicación.");
        return _dialogs.ShowAlertAsync(ReactFailedTitle, FriendsViewModel.UnexpectedErrorMessage);
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la pantalla de actividad.");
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
        _logger.LogWarning(ex, "No se pudo navegar desde la actividad.");
        ErrorMessage = AppResources.Activity_NavigationFailed;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Elemento observable de la actividad. Los recuentos cambian sin recrear la tarjeta. Sus comandos son propios, así que
/// solo hay una reacción (o retirada) en vuelo por publicación y las demás publicaciones siguen disponibles.
/// </summary>
public sealed class ActivityEntry : ObservableObject
{
    private readonly Func<ActivityEntry, ReactionOption?, Task> _react;
    private readonly Func<ActivityEntry, Task> _retract;
    private ActivityItem _item;

    public ActivityEntry(ActivityItem item, string relativeDate, Func<ActivityEntry, ReactionOption?, Task> react,
        Func<ActivityEntry, Task> retract, Func<Exception, Task> onError)
    {
        _item = item;
        _react = react;
        _retract = retract;
        RelativeDate = relativeDate;
        AuthorName = item.IsOwn ? AppResources.Activity_You : FriendEntry.NameOrDefault(item.AuthorDisplayName);
        AvatarSeed = AvatarView.SeedFor(item.AuthorAccountId);
        var definition = item.Achievement;
        if (item.Kind == SocialPostKind.WeeklyGoal)
        {
            Symbol = AchievementSymbol.Goal;
            Title = string.Format(CultureInfo.CurrentCulture,
                item.IsOwn ? AppResources.Activity_OwnWeeklyGoalTitle : AppResources.Activity_FriendWeeklyGoalTitle,
                item.GoalMinutes ?? 0);
            StoryAction = string.Format(CultureInfo.CurrentCulture,
                item.IsOwn ? AppResources.Activity_StoryOwnWeeklyGoal : AppResources.Activity_StoryFriendWeeklyGoal,
                StudyStatsService.FormatDuration(item.GoalMinutes ?? 0));
        }
        else
        {
            Symbol = definition?.Symbol ?? AchievementSymbol.Unknown;
            Level = definition?.Level ?? 1;
            Title = definition?.Name ?? SharedAchievementEntry.UnknownAchievementName;
            StoryAction = definition is null
                ? item.IsOwn ? AppResources.Activity_StoryOwnUnknownAchievement : AppResources.Activity_StoryFriendUnknownAchievement
                : string.Format(CultureInfo.CurrentCulture,
                    item.IsOwn ? AppResources.Activity_StoryOwnAchievement : AppResources.Activity_StoryFriendAchievement, Title);
        }
        Applause = new ReactionOption(ReactionType.Applause);
        Cheer = new ReactionOption(ReactionType.Cheer);
        Fire = new ReactionOption(ReactionType.Fire);
        Party = new ReactionOption(ReactionType.Party);
        ApplyReactions(item.Reactions);
        ReactCommand = new AsyncRelayCommand<ReactionOption>(option => _react(this, option), onError);
        RetractCommand = new AsyncRelayCommand(() => _retract(this), onError);
    }

    /// <summary>Datos del servicio (con las reacciones vigentes).</summary>
    public ActivityItem Item => _item;
    public Guid PostId => _item.PostId;
    public bool IsOwn => _item.IsOwn;
    public bool CanReact => !_item.IsOwn;
    /// <summary>«Tú» en las propias; si no, el nombre visible del autor (va en negrita al principio de la frase).</summary>
    public string AuthorName { get; }
    /// <summary>Semilla del color del avatar: el Id público de la cuenta del autor, nunca el correo.</summary>
    public string AvatarSeed { get; }
    public AchievementSymbol Symbol { get; }
    public int Level { get; } = 1;
    /// <summary>Nombre del logro o «Ha cumplido su meta semanal: N min» (confirmación de retirar).</summary>
    public string Title { get; }
    /// <summary>Resto de la frase tras el nombre: «cumplió su meta semanal de 6 h», «consiguió el logro «Constancia»».</summary>
    public string StoryAction { get; }
    /// <summary>«Hace 5 min», «Ayer», «3 de noviembre»…</summary>
    public string RelativeDate { get; }

    public ReactionOption Applause { get; }
    public ReactionOption Cheer { get; }
    public ReactionOption Fire { get; }
    public ReactionOption Party { get; }

    /// <summary>Pulsar una reacción: la pone, la sustituye o, si ya es la propia, la quita.</summary>
    public AsyncRelayCommand<ReactionOption> ReactCommand { get; }
    /// <summary>Retirar una publicación propia (pide confirmación).</summary>
    public AsyncRelayCommand RetractCommand { get; }

    /// <summary>«3 reacciones», «Sin reacciones».</summary>
    public string ReactionsSummary => SharingMessages.ReactionCount(_item.Reactions.Total);

    /// <summary>Descripción única de la cabecera de la tarjeta para lectores de pantalla.</summary>
    public string Description => $"{AuthorName} {StoryAction}. {RelativeDate}. {ReactionsSummary}.";
    /// <summary>
    /// Descripción de la cabecera de la tarjeta: en las propias. En las ajenas la lleva el botón que abre el perfil del
    /// autor (encima de la cabecera, para el foco del teclado), así que la cabecera no se anuncia dos veces.
    /// </summary>
    public string HeaderDescription => IsOwn ? Description : string.Empty;
    public string RetractDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Activity_RetractDescription, Title);
    public string AuthorHint => IsOwn ? string.Empty : string.Format(CultureInfo.CurrentCulture, AppResources.Activity_AuthorHint, AuthorName);

    /// <summary>Recuentos y reacción propia nuevos (respuesta del servidor o recarga).</summary>
    internal void ApplyReactions(ReactionSummary summary)
    {
        _item = _item with { Reactions = summary };
        Applause.Apply(summary);
        Cheer.Apply(summary);
        Fire.Apply(summary);
        Party.Apply(summary);
        OnPropertyChanged(nameof(Item));
        OnPropertyChanged(nameof(ReactionsSummary));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HeaderDescription));
    }

    /// <summary>Misma publicación con otras reacciones.</summary>
    internal void Update(ActivityItem item) => ApplyReactions(item.Reactions);
}

/// <summary>Botón de una reacción con su recuento y si es la propia.</summary>
public sealed class ReactionOption(ReactionType type) : ObservableObject
{
    private int _count;
    private bool _isMine;

    public ReactionType Type { get; } = type;
    public string Name { get; } = ReactionTypes.DisplayName(type);

    public int Count
    {
        get => _count;
        private set { if (SetProperty(ref _count, value)) NotifyTexts(); }
    }

    /// <summary>Es la reacción propia: el botón se resalta y lleva una marca (no solo color).</summary>
    public bool IsMine
    {
        get => _isMine;
        private set { if (SetProperty(ref _isMine, value)) NotifyTexts(); }
    }

    /// <summary>«Aplauso 3» o «✓ Aplauso 3» si es la propia.</summary>
    public string Text => IsMine ? $"✓ {Name} {Count}" : $"{Name} {Count}";

    /// <summary>«Aplauso: 3 reacciones, incluida la tuya».</summary>
    public string Description => string.Format(CultureInfo.CurrentCulture,
        IsMine ? AppResources.Activity_ReactionDescriptionMine : AppResources.Activity_ReactionDescription,
        Name, SharingMessages.ReactionCount(Count).ToLower(CultureInfo.CurrentCulture));

    public string Hint => IsMine
        ? AppResources.Activity_ReactionRemoveHint
        : string.Format(CultureInfo.CurrentCulture, AppResources.Activity_ReactionAddHint, Name);

    internal void Apply(ReactionSummary summary)
    {
        Count = summary.CountOf(Type);
        IsMine = summary.Mine == Type;
    }

    private void NotifyTexts()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(Hint));
    }
}
