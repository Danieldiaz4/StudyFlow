using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>CreateChallengePage</c> («Nuevo reto»): título, fecha de inicio (de mañana a +30 días en la zona del
/// dispositivo), meta propia en minutos y amigos invitados (máximo <see cref="ChallengeRules.MaxInvitees"/>). Valida con
/// el servicio (<see cref="ChallengeRules"/>) y muestra los errores por campo. Al crear, sustituye esta página por el
/// detalle del reto.
/// </summary>
public sealed class CreateChallengeViewModel : BaseViewModel
{
    public const string Route = "nuevo-reto";
    public const int DefaultGoalMinutes = 120;
    public static string FriendsLoadingDescription => AppResources.CreateChallenge_FriendsLoading;
    public static string CreatingDescription => AppResources.CreateChallenge_Creating;
    public static string NoFriendsMessage => AppResources.CreateChallenge_NoFriends;
    public static string CreatedAnnouncement => AppResources.CreateChallenge_CreatedAnnouncement;
    public static string NavigationFailedMessage => AppResources.CreateChallenge_NavigationFailed;

    private readonly IChallengesService _challenges;
    private readonly IFriendsService _friends;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<CreateChallengeViewModel> _logger;

    private CancellationTokenSource? _friendsCts;
    private bool _isVisible;
    private bool _created;
    private bool _friendsLoaded;
    private bool _isLoadingFriends;
    private string _title = string.Empty;
    private DateTime? _startDate;
    private DateTime _minimumDate;
    private DateTime _maximumDate;
    private string _goalMinutesText = DefaultGoalMinutes.ToString(CultureInfo.InvariantCulture);
    private string? _titleError;
    private string? _startDateError;
    private string? _goalError;
    private string? _inviteesError;
    private string? _friendsMessage;

    public CreateChallengeViewModel(IChallengesService challenges, IFriendsService friends, INavigationService navigation,
        IAccessibilityAnnouncer announcer, ILogger<CreateChallengeViewModel> logger)
    {
        _challenges = challenges;
        _friends = friends;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        CreateCommand = new AsyncRelayCommand(CreateAsync, OnUnexpectedErrorAsync, () => !IsBusy && !_created);
        ToggleFriendCommand = new AsyncRelayCommand<FriendOption>(ToggleFriendAsync, OnUnexpectedErrorAsync);
        RetryFriendsCommand = new AsyncRelayCommand(() => LoadFriendsAsync(), OnUnexpectedErrorAsync, () => !IsLoadingFriends);
    }

    /// <summary>Título tal como se escribe (el servicio lo recorta).</summary>
    public string Title
    {
        get => _title;
        set { if (SetProperty(ref _title, value ?? string.Empty)) TitleError = null; }
    }

    /// <summary>
    /// Tope holgado del <c>Entry</c> del título (el límite real, <see cref="ChallengeRules.TitleMaxLength"/>, se cuenta en
    /// grafemas y lo comprueba la validación, que muestra el error).
    /// </summary>
    public const int TitleInputMaxLength = 120;

    /// <summary>Fecha de inicio elegida (el <c>DatePicker</c> de .NET 10 usa <see cref="Nullable{DateTime}"/>).</summary>
    public DateTime? StartDate
    {
        get => _startDate;
        set { if (SetProperty(ref _startDate, value?.Date)) StartDateError = null; }
    }

    /// <summary>Mañana (en la zona del dispositivo).</summary>
    public DateTime MinimumDate
    {
        get => _minimumDate;
        private set => SetProperty(ref _minimumDate, value);
    }

    /// <summary>Dentro de 30 días.</summary>
    public DateTime MaximumDate
    {
        get => _maximumDate;
        private set => SetProperty(ref _maximumDate, value);
    }

    /// <summary>Meta propia en minutos, como texto del campo numérico.</summary>
    public string GoalMinutesText
    {
        get => _goalMinutesText;
        set { if (SetProperty(ref _goalMinutesText, value ?? string.Empty)) GoalError = null; }
    }

    public string? TitleError
    {
        get => _titleError;
        private set { if (SetProperty(ref _titleError, value)) OnPropertyChanged(nameof(HasTitleError)); }
    }

    public bool HasTitleError => !string.IsNullOrEmpty(TitleError);

    public string? StartDateError
    {
        get => _startDateError;
        private set { if (SetProperty(ref _startDateError, value)) OnPropertyChanged(nameof(HasStartDateError)); }
    }

    public bool HasStartDateError => !string.IsNullOrEmpty(StartDateError);

    public string? GoalError
    {
        get => _goalError;
        private set { if (SetProperty(ref _goalError, value)) OnPropertyChanged(nameof(HasGoalError)); }
    }

    public bool HasGoalError => !string.IsNullOrEmpty(GoalError);

    public string? InviteesError
    {
        get => _inviteesError;
        private set { if (SetProperty(ref _inviteesError, value)) OnPropertyChanged(nameof(HasInviteesError)); }
    }

    public bool HasInviteesError => !string.IsNullOrEmpty(InviteesError);

    /// <summary>Amigos que se pueden invitar (en el orden del servicio: por nombre).</summary>
    public ObservableCollection<FriendOption> Friends { get; } = [];

    public int SelectedCount => Friends.Count(f => f.IsSelected);

    /// <summary>«2 de 5 elegidos».</summary>
    public string SelectionSummary =>
        string.Format(CultureInfo.CurrentCulture, AppResources.CreateChallenge_SelectionSummary, SelectedCount, ChallengeRules.MaxInvitees);

    public bool CanSelectMore => SelectedCount < ChallengeRules.MaxInvitees;

    public bool IsLoadingFriends
    {
        get => _isLoadingFriends;
        private set
        {
            if (!SetProperty(ref _isLoadingFriends, value)) return;
            RetryFriendsCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Sin amigos o fallo al cargarlos (no impide crear el reto).</summary>
    public string? FriendsMessage
    {
        get => _friendsMessage;
        private set { if (SetProperty(ref _friendsMessage, value)) OnPropertyChanged(nameof(HasFriendsMessage)); }
    }

    public bool HasFriendsMessage => !string.IsNullOrEmpty(FriendsMessage);

    /// <summary>Se puede reintentar la carga de amigos (falló y no hay lista).</summary>
    public bool CanRetryFriends => !_friendsLoaded && !IsLoadingFriends;

    /// <summary>Sin operación en curso: el formulario se puede editar.</summary>
    public bool IsIdle => !IsBusy;

    public AsyncRelayCommand CreateCommand { get; }
    /// <summary>Marca o desmarca un amigo (al tocar su nombre).</summary>
    public AsyncRelayCommand<FriendOption> ToggleFriendCommand { get; }
    public AsyncRelayCommand RetryFriendsCommand { get; }

    /// <summary>Al aparecer: limita las fechas al rango vigente y carga los amigos (caché del servicio si la hay).</summary>
    public Task InitializeAsync()
    {
        _isVisible = true;
        var range = _challenges.GetStartDateRange();
        MinimumDate = range.Earliest.ToDateTime(TimeOnly.MinValue);
        MaximumDate = range.Latest.ToDateTime(TimeOnly.MinValue);
        if (StartDate is not { } date || !range.Contains(DateOnly.FromDateTime(date))) StartDate = MinimumDate;
        return _friendsLoaded ? Task.CompletedTask : LoadFriendsAsync();
    }

    /// <summary>Al salir: cancela la carga de amigos. Una creación en curso no se cancela (el servidor puede haberla hecho).</summary>
    public void Suspend()
    {
        _isVisible = false;
        _friendsCts?.Cancel();
    }

    private async Task LoadFriendsAsync()
    {
        if (IsLoadingFriends) return;
        var cts = new CancellationTokenSource();
        _friendsCts = cts;
        IsLoadingFriends = true;
        FriendsMessage = null;
        NotifyFriends();
        try
        {
            // Sin caché: una amistad aceptada en otro dispositivo después de abrir «Amigos» debe poder invitarse ya.
            var result = await _friends.GetSummaryAsync(forceRefresh: true, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (result.Value is { } summary)
            {
                ApplyFriends(summary.Friends);
                _friendsLoaded = true;
                if (summary.Friends.Count == 0) FriendsMessage = NoFriendsMessage;
            }
            else
            {
                FriendsMessage = string.Format(CultureInfo.CurrentCulture, AppResources.CreateChallenge_FriendsFailed,
                    ChallengeMessages.DescribeFriendsFailure(result));
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Carga de amigos para el reto cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado al cargar los amigos para el reto.");
            if (!cts.IsCancellationRequested) FriendsMessage = CommonMessages.UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_friendsCts, cts)) _friendsCts = null;
            cts.Dispose();
            IsLoadingFriends = false;
            NotifyFriends();
        }
    }

    /// <summary>Conserva la selección de quienes siguen en la lista.</summary>
    private void ApplyFriends(IReadOnlyList<FriendItem> friends)
    {
        var selected = Friends.Where(f => f.IsSelected).Select(f => f.AccountId).ToHashSet();
        Friends.Clear();
        foreach (var friend in friends)
        {
            var option = new FriendOption(friend.AccountId, friend.DisplayName, CanSelect, OnSelectionChanged);
            if (selected.Contains(friend.AccountId)) option.IsSelected = true;
            Friends.Add(option);
        }
        UpdateSelectable();
    }

    private Task ToggleFriendAsync(FriendOption? option)
    {
        if (option is not null && IsIdle) option.IsSelected = !option.IsSelected;
        return Task.CompletedTask;
    }

    /// <summary>Al pasar del máximo, la casilla vuelve a su estado y se explica el motivo.</summary>
    private bool CanSelect(FriendOption option)
    {
        if (CanSelectMore) return true;
        InviteesError = string.Format(CultureInfo.CurrentCulture, AppResources.ChallengeRules_MaxInvitees, ChallengeRules.MaxInvitees);
        _announcer.Announce(InviteesError);
        return false;
    }

    private void OnSelectionChanged(FriendOption option)
    {
        if (CanSelectMore || option.IsSelected) InviteesError = null;
        UpdateSelectable();
    }

    private void UpdateSelectable()
    {
        var canSelectMore = CanSelectMore;
        foreach (var friend in Friends) friend.IsSelectable = friend.IsSelected || canSelectMore;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanSelectMore));
    }

    private async Task CreateAsync()
    {
        if (IsBusy || _created) return;
        ErrorMessage = null;
        ClearFieldErrors();
        var goal = ParseGoal();
        if (goal is null || StartDate is null)
        {
            if (goal is null) GoalError = ChallengeMessages.GoalHelp;
            if (StartDate is null) StartDateError = AppResources.CreateChallenge_StartDateRequired;
            _announcer.Announce(CommonMessages.CheckDataMessage);
            return;
        }

        SetBusy(true);
        try
        {
            var invitees = Friends.Where(f => f.IsSelected).Select(f => f.AccountId).ToArray();
            var result = await _challenges.CreateChallengeAsync(Title, DateOnly.FromDateTime(StartDate.Value), goal.Value, invitees);
            if (result.IsSuccess && result.Value is { } detail)
            {
                _created = true;
                _announcer.Announce(CreatedAnnouncement);
                await OpenDetailAsync(detail.Id);
                return;
            }
            ApplyFailure(result);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Sustituye «Nuevo reto» por el detalle (atrás vuelve a «Retos»).</summary>
    private async Task OpenDetailAsync(Guid challengeId)
    {
        if (!_isVisible) return;
        try
        {
            await _navigation.GoToAsync($"../{ChallengeDetailViewModel.Route}", ChallengeDetailViewModel.BuildParameters(challengeId));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo abrir el reto recién creado.");
            ErrorMessage = NavigationFailedMessage;
        }
    }

    private void ApplyFailure(ChallengesResult result)
    {
        if (result.Status == ChallengesResultStatus.ValidationFailed)
        {
            TitleError = ChallengeMessages.FieldError(result, ChallengeFields.Title);
            StartDateError = ChallengeMessages.FieldError(result, ChallengeFields.StartDate);
            GoalError = ChallengeMessages.FieldError(result, ChallengeFields.GoalMinutes);
            InviteesError = ChallengeMessages.FieldError(result, ChallengeFields.InviteeIds);
            var zone = ChallengeMessages.FieldError(result, ChallengeFields.TimeZoneId);
            var anyField = HasTitleError || HasStartDateError || HasGoalError || HasInviteesError;
            if (zone is not null) ErrorMessage = ChallengeMessages.InvalidTimeZoneMessage;
            else if (!anyField) ErrorMessage = CommonMessages.CheckDataMessage;
            _announcer.Announce(ErrorMessage ?? CommonMessages.CheckDataMessage);
            return;
        }
        if (result.Status == ChallengesResultStatus.NotFriends) InviteesError = ChallengeMessages.NotFriendsMessage;
        ErrorMessage = ChallengeMessages.DescribeFailure(result);
        _announcer.Announce(ErrorMessage);
    }

    /// <summary>Minutos escritos, o null si no es un número entero.</summary>
    private int? ParseGoal() =>
        int.TryParse(GoalMinutesText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var minutes) ? minutes : null;

    private void ClearFieldErrors()
    {
        TitleError = null;
        StartDateError = null;
        GoalError = null;
        InviteesError = null;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        CreateCommand.NotifyCanExecuteChanged();
    }

    private void NotifyFriends()
    {
        OnPropertyChanged(nameof(CanRetryFriends));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado al crear un reto.");
        ErrorMessage = CommonMessages.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }
}

/// <summary>Amigo que se puede invitar a un reto (casilla de selección múltiple).</summary>
public sealed class FriendOption : ObservableObject
{
    private readonly Func<FriendOption, bool> _canSelect;
    private readonly Action<FriendOption> _changed;
    private bool _isSelected;
    private bool _isSelectable = true;

    public FriendOption(Guid accountId, string? displayName, Func<FriendOption, bool> canSelect, Action<FriendOption> changed)
    {
        AccountId = accountId;
        DisplayName = FriendEntry.NameOrDefault(displayName);
        _canSelect = canSelect;
        _changed = changed;
    }

    public Guid AccountId { get; }
    public string DisplayName { get; }

    /// <summary>Elegido. Si se intenta elegir por encima del máximo, se rechaza y la casilla vuelve a su estado.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value == _isSelected) return;
            if (value && !_canSelect(this))
            {
                OnPropertyChanged();
                return;
            }
            _isSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Description));
            _changed(this);
        }
    }

    /// <summary>false cuando ya se han elegido cinco y este no es uno de ellos.</summary>
    public bool IsSelectable
    {
        get => _isSelectable;
        internal set => SetProperty(ref _isSelectable, value);
    }

    /// <summary>«Invitar a Ana, elegido» para lectores de pantalla.</summary>
    public string Description => string.Format(CultureInfo.CurrentCulture,
        IsSelected ? AppResources.CreateChallenge_FriendSelected : AppResources.CreateChallenge_FriendNotSelected, DisplayName);
}
