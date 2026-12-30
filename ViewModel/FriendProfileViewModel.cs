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
/// ViewModel de <c>FriendProfilePage</c>: vitrina y logros compartidos de una amistad. Recibe <see cref="AccountIdParameter"/>
/// y <see cref="DisplayNameParameter"/> por navegación (<see cref="IQueryAttributable"/>). Si el perfil ya no está
/// disponible (sin amistad o con bloqueo), avisa «Este perfil ya no está disponible» y vuelve atrás. Mientras la página
/// está visible escucha <see cref="IAuthenticatedApiCaller.AccountChanged"/> y nunca aplica datos de otra cuenta.
/// </summary>
public sealed class FriendProfileViewModel : BaseViewModel, IQueryAttributable
{
    /// <summary>Ruta de detalle de Shell (se abre desde «Amigos» o desde «Actividad»).</summary>
    public const string Route = "perfil-amigo";
    public const string AccountIdParameter = "accountId";
    public const string DisplayNameParameter = "displayName";
    public static string NotFoundTitle => AppResources.FriendProfile_NotFoundTitle;
    public static string LoadingDescription => AppResources.FriendProfile_Loading;

    private readonly ISharingService _sharing;
    private readonly IAuthenticatedApiCaller _account;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<FriendProfileViewModel> _logger;
    private readonly TimeProvider _time;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _accountChangeTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _attempted;
    private bool _loaded;
    private bool _closing;
    private Guid? _shownAccountId;
    private Guid _friendAccountId;
    private string _displayName = FriendEntry.UnnamedDisplayName;
    private bool _requiresSignIn;
    private string _signInMessage = SharingMessages.NotSignedInMessage;
    private string? _staleNotice;

    /// <param name="time">Reloj y zona horaria de las fechas mostradas; por defecto, los del sistema.</param>
    public FriendProfileViewModel(ISharingService sharing, IAuthenticatedApiCaller account, IDialogService dialogs,
        INavigationService navigation, IAccessibilityAnnouncer announcer, ILogger<FriendProfileViewModel> logger,
        TimeProvider? time = null)
    {
        _sharing = sharing;
        _account = account;
        _dialogs = dialogs;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(LoadAsync), OnUnexpectedErrorAsync, () => !IsBusy && !RequiresSignIn);
        OpenAccountCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(AccountViewModel.Route), OnNavigationErrorAsync);
    }

    /// <summary>Parámetros de navegación para abrir el perfil de <paramref name="accountId"/>.</summary>
    public static Dictionary<string, object> BuildParameters(Guid accountId, string displayName) => new()
    {
        [AccountIdParameter] = accountId,
        [DisplayNameParameter] = displayName
    };

    /// <summary>Cuenta de la amistad cuyo perfil se muestra.</summary>
    public Guid FriendAccountId => _friendAccountId;

    /// <summary>Semilla del color del avatar de la cabecera: el Id público de la cuenta, nunca el correo.</summary>
    public string AvatarSeed => AvatarView.SeedFor(_friendAccountId);

    /// <summary>Nombre visible (el recibido al navegar y, tras cargar, el del servidor). También es el título.</summary>
    public string DisplayName
    {
        get => _displayName;
        private set { if (SetProperty(ref _displayName, FriendEntry.NameOrDefault(value))) OnPropertyChanged(nameof(ShowcaseTitle)); }
    }

    public string ShowcaseTitle => string.Format(CultureInfo.CurrentCulture, AppResources.FriendProfile_ShowcaseTitle, DisplayName);

    /// <summary>Vitrina en orden (hasta tres logros).</summary>
    public ObservableCollection<SharedAchievementEntry> Showcase { get; } = [];

    /// <summary>Todos los logros compartidos.</summary>
    public ObservableCollection<SharedAchievementEntry> Achievements { get; } = [];

    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) NotifyState(); }
    }

    public string SignInMessage
    {
        get => _signInMessage;
        private set => SetProperty(ref _signInMessage, value);
    }

    /// <summary>Hay perfil que mostrar (del servidor o la caché) y sesión.</summary>
    public bool ShowContent => _attempted && _loaded && !RequiresSignIn;

    /// <summary>No se ha podido cargar y no hay copia anterior.</summary>
    public bool ShowUnknown => _attempted && !_loaded && !RequiresSignIn && !IsBusy;

    public bool NoShowcase => ShowContent && Showcase.Count == 0;

    /// <summary>Perfil cargado sin ningún logro compartido.</summary>
    public override bool IsEmpty => ShowContent && Achievements.Count == 0;

    /// <summary>«Datos de las 18:30. Puede que no estén actualizados.» si viene de la caché.</summary>
    public string? StaleNotice
    {
        get => _staleNotice;
        private set { if (SetProperty(ref _staleNotice, value)) OnPropertyChanged(nameof(HasStaleNotice)); }
    }

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand OpenAccountCommand { get; }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(AccountIdParameter, out var id))
        {
            var accountId = id switch
            {
                Guid guid => guid,
                string text when Guid.TryParse(text, out var parsed) => parsed,
                _ => Guid.Empty
            };
            if (accountId != _friendAccountId)
            {
                _friendAccountId = accountId;
                OnPropertyChanged(nameof(AvatarSeed));
                ClearProfile();
            }
        }
        if (query.TryGetValue(DisplayNameParameter, out var name) && name is string displayName) DisplayName = displayName;
    }

    /// <summary>Al aparecer la página: escucha los cambios de cuenta y carga el perfil.</summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _account.AccountChanged -= OnAccountChanged;
        _account.AccountChanged += OnAccountChanged;
        if (_attempted && _account.CurrentAccountId != _shownAccountId) ResetForAccountChange();
        return RunAsync(LoadAsync);
    }

    /// <summary>Al salir de la página: deja de escuchar la cuenta y cancela la carga en curso.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _account.AccountChanged -= OnAccountChanged;
        _operationCts?.Cancel();
    }

    /// <summary>Espera a que termine la recarga lanzada por el último cambio de cuenta (para tests).</summary>
    internal Task WhenAccountChangeHandledAsync() => _accountChangeTask;

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleAccountChanged();
        else context.Post(static state => ((FriendProfileViewModel)state!).HandleAccountChanged(), this);
    }

    private void HandleAccountChanged()
    {
        if (!_isVisible) return;
        var message = RequiresSignIn ? SignInMessage : SharingMessages.SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            ShowSignInRequired(message);
            return;
        }
        // Otra cuenta: el servicio dirá si esta persona también es su amistad (si no, NotFound y se vuelve atrás).
        _accountChangeTask = RunAsync(LoadAsync);
    }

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
            _logger.LogDebug("Carga del perfil de una amistad cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en el perfil de una amistad.");
            if (!cts.IsCancellationRequested) ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            SetBusy(false);
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (_friendAccountId == Guid.Empty)
        {
            await CloseAsNotFoundAsync();
            return;
        }
        var generation = _generation;
        ErrorMessage = null;
        var result = await _sharing.GetFriendProfileAsync(_friendAccountId, token);
        if (token.IsCancellationRequested || generation != _generation) return;
        switch (result.Status)
        {
            case SharingResultStatus.NotSignedIn:
                ResetForAccountChange();
                ShowSignInRequired(SharingMessages.NotSignedInMessage);
                return;
            case SharingResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(SharingMessages.SessionExpiredMessage);
                return;
            case SharingResultStatus.AccountChanged:
                // Lo gestiona HandleAccountChanged al llegar el evento.
                ResetForAccountChange();
                return;
            case SharingResultStatus.NotFound:
                ClearProfile();
                await CloseAsNotFoundAsync();
                return;
        }
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();
        if (result.Value is { } profile) ApplyProfile(profile);
        if (result.IsSuccess && result.Value is { IsFromCache: false })
        {
            StaleNotice = null;
        }
        else
        {
            StaleNotice = result.Value is { } shown ? SharingMessages.BuildStaleNotice(shown.RetrievedAtUtc, _time) : null;
            if (!result.IsSuccess)
            {
                ErrorMessage = SharingMessages.DescribeFailure(result);
                _announcer.Announce(ErrorMessage);
            }
        }
    }

    /// <summary>«Este perfil ya no está disponible» y vuelta a la pantalla anterior (si la página sigue visible).</summary>
    private async Task CloseAsNotFoundAsync()
    {
        _closing = true;
        MarkAttempted();
        if (!_isVisible) return;
        await _dialogs.ShowAlertAsync(NotFoundTitle, SharingMessages.ProfileNotFoundMessage);
        if (!_isVisible) return;
        try
        {
            await _navigation.GoToAsync("..");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo volver atrás desde un perfil no disponible.");
            ErrorMessage = SharingMessages.ProfileNotFoundMessage;
        }
    }

    private void ApplyProfile(FriendProfile profile)
    {
        DisplayName = profile.DisplayName;
        Replace(Showcase, profile.Showcase.Where(p => p.Kind == SocialPostKind.Achievement));
        Replace(Achievements, profile.Achievements.Where(p => p.Kind == SocialPostKind.Achievement));
        _loaded = true;
        NotifyState();
    }

    /// <summary>Sustituye la lista solo si cambia (un Reset hace saltar la lista al principio).</summary>
    private void Replace(ObservableCollection<SharedAchievementEntry> target, IEnumerable<SharedPost> posts)
    {
        var entries = posts.Select(p => new SharedAchievementEntry(p, _time)).ToList();
        if (entries.Count == target.Count && entries.Zip(target).All(pair => pair.First.HasSameContent(pair.Second))) return;
        target.Clear();
        foreach (var entry in entries) target.Add(entry);
    }

    private void ClearProfile()
    {
        Showcase.Clear();
        Achievements.Clear();
        _loaded = false;
        StaleNotice = null;
        ErrorMessage = null;
        NotifyState();
    }

    private void ResetForAccountChange()
    {
        _generation++;
        _shownAccountId = null;
        ClearProfile();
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
        OnPropertyChanged(nameof(ShowUnknown));
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowUnknown));
        OnPropertyChanged(nameof(NoShowcase));
        NotifyEmptyChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en el perfil de una amistad.");
        ErrorMessage = FriendsViewModel.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir la cuenta desde el perfil de una amistad.");
        ErrorMessage = AppResources.Friends_AccountNavigationFailed;
        return Task.CompletedTask;
    }
}

/// <summary>Logro compartido por una amistad (vitrina o lista), con los textos del catálogo de esta versión.</summary>
public sealed class SharedAchievementEntry
{
    public static string UnknownAchievementName => AppResources.FriendProfile_UnknownAchievementName;

    public SharedAchievementEntry(SharedPost post, TimeProvider time)
    {
        PostId = post.PostId;
        var definition = post.Achievement;
        Name = definition?.Name ?? UnknownAchievementName;
        Symbol = definition?.Symbol ?? AchievementSymbol.Unknown;
        Level = definition?.Level ?? 1;
        Condition = definition?.Description ?? AppResources.FriendProfile_UnknownAchievementCondition;
        Detail = string.Format(CultureInfo.CurrentCulture, AppResources.FriendProfile_EarnedOn,
            SharingMessages.FormatDate(post.OccurredAtUtc, time));
    }

    public Guid PostId { get; }
    public string Name { get; }
    public AchievementSymbol Symbol { get; }
    public int Level { get; }
    public string Condition { get; }
    /// <summary>«Conseguido el 3 de noviembre de 2026».</summary>
    public string Detail { get; }
    /// <summary>Descripción única de la tarjeta para lectores de pantalla.</summary>
    public string Description => $"{Name}. {Condition}. {Detail}.";

    internal bool HasSameContent(SharedAchievementEntry other) =>
        PostId == other.PostId && Name == other.Name && Detail == other.Detail;
}
