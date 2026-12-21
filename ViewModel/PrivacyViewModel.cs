using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>PrivacyPage</c> («Privacidad»): interruptor «Aceptar solicitudes nuevas», cuentas bloqueadas con
/// «Desbloquear», qué datos guarda el servidor y eliminación de la cuenta. Solo tiene sentido con sesión (se abre desde
/// «Cuenta»); si no la hay o caduca, explica que hace falta entrar.
/// <para>
/// Carga en <see cref="InitializeAsync"/> el ajuste y la lista en paralelo; si el servidor falla, muestra el último valor
/// conocido de esta cuenta con un aviso. Una operación a la vez (<see cref="BaseViewModel.IsBusy"/>); si la página
/// desaparece, se cancela y su resultado no se aplica. Mientras la página está visible escucha
/// <see cref="IAuthenticatedApiCaller.AccountChanged"/> y nunca aplica una respuesta de la cuenta anterior.
/// </para>
/// </summary>
public sealed class PrivacyViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde «Cuenta», solo con sesión).</summary>
    public const string Route = "privacidad";

    // Mensajes generales.
    public static string UnexpectedErrorMessage => FriendsViewModel.UnexpectedErrorMessage;
    public static string CheckDataMessage => FriendsViewModel.CheckDataMessage;
    public static string NotSignedInMessage => AppResources.Privacy_NotSignedIn;
    public static string SessionExpiredMessage => AppResources.Privacy_SessionExpired;
    public static string SignedOutMessage => AppResources.Privacy_SignedOut;
    public static string NoNetworkMessage => AppResources.Privacy_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.Privacy_ServerNotConfigured;
    public static string StaleDataNotice => AppResources.Privacy_StaleData;
    public static string NavigationFailedMessage => AppResources.Privacy_NavigationFailed;

    // Aceptar solicitudes nuevas.
    public static string RequestsOpenNotice => AppResources.Privacy_RequestsOpen;
    public static string RequestsClosedNotice => AppResources.Privacy_RequestsClosed;

    // Compartir automáticamente (etapa 3).
    public static string AutoShareAchievementsOnNotice => AppResources.Privacy_AutoShareAchievementsOn;
    public static string AutoShareAchievementsOffNotice => AppResources.Privacy_AutoShareAchievementsOff;
    public static string AutoShareWeeklyGoalsOnNotice => AppResources.Privacy_AutoShareWeeklyGoalsOn;
    public static string AutoShareWeeklyGoalsOffNotice => AppResources.Privacy_AutoShareWeeklyGoalsOff;

    // Bloqueados.
    public static string UnblockTitle => AppResources.Privacy_UnblockTitle;
    public static string UnblockAccept => AppResources.Privacy_Unblock;
    public static string UnblockFailedTitle => AppResources.Privacy_UnblockFailedTitle;

    // Eliminar cuenta.
    public static string PasswordRequiredMessage => AccountViewModel.PasswordRequiredMessage;
    public static string InvalidPasswordMessage => AppResources.Privacy_InvalidPassword;
    public static string ConfirmIrreversibleRequiredMessage => AppResources.Privacy_ConfirmIrreversibleRequired;
    public static string DeleteNoNetworkMessage => AppResources.Privacy_DeleteNoNetwork;
    public static string DeleteTitle => AppResources.Privacy_DeleteConfirmTitle;
    public static string DeleteMessage => AppResources.Privacy_DeleteConfirmMessage;
    public static string DeleteAccept => AppResources.Privacy_DeleteAccount;
    public static string DeletedTitle => AppResources.Privacy_DeletedTitle;
    public static string DeletedMessage => AppResources.Privacy_DeletedMessage;

    // Descripciones accesibles del indicador de carga.
    public static string LoadingDescription => AppResources.Privacy_LoadingDescription;
    public static string SavingDescription => AppResources.Privacy_SavingDescription;
    public static string UnblockingDescription => AppResources.Privacy_UnblockingDescription;
    public static string DeletingDescription => AppResources.Privacy_DeletingDescription;

    private readonly IFriendsService _friends;
    private readonly IAccountService _accounts;
    private readonly IAuthenticatedApiCaller _account;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<PrivacyViewModel> _logger;
    private readonly TimeProvider _time;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _accountChangeTask = Task.CompletedTask;
    private Task _toggleTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _reloadWhenIdle;
    private bool _attempted;
    private bool _awaitingConfirmation;
    private bool _deleting;
    private bool _deleted;
    private Guid? _shownAccountId;
    private PrivacySettings? _privacy;
    private bool _acceptsFriendRequests = true;
    private bool _autoShareAchievements;
    private bool _autoShareWeeklyGoals;
    private bool _blockedLoaded;
    private bool _requiresSignIn;
    private string _signInMessage = NotSignedInMessage;
    private string _busyDescription = LoadingDescription;
    private string? _staleNotice;
    private string? _privacyError;
    private string? _privacyNotice;
    private string _deletePassword = string.Empty;
    private string? _deletePasswordError;
    private string? _deleteError;
    private bool _confirmIrreversible;
    private PrivacyListSection _listHeader;
    private PrivacyListSection _listFooter;
    private string _headerLayout;
    private string _footerLayout;
    private bool _sectionsRefreshPending;

    /// <param name="time">Zona horaria de las fechas mostradas; por defecto, la del sistema.</param>
    public PrivacyViewModel(IFriendsService friends, IAccountService accounts, IAuthenticatedApiCaller account,
        IDialogService dialogs, INavigationService navigation, IAccessibilityAnnouncer announcer,
        ILogger<PrivacyViewModel> logger, TimeProvider? time = null)
    {
        _friends = friends;
        _accounts = accounts;
        _account = account;
        _dialogs = dialogs;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(LoadAsync, LoadingDescription), OnUnexpectedErrorAsync,
            () => !IsBusy && !RequiresSignIn);
        UnblockCommand = new AsyncRelayCommand<BlockedEntry>(UnblockAsync, OnUnexpectedErrorAsync);
        DeleteAccountCommand = new AsyncRelayCommand(DeleteAccountAsync, OnUnexpectedErrorAsync, () => !IsBusy && ShowContent);
        ToggleConfirmIrreversibleCommand = new RelayCommand(() => ConfirmIrreversible = !ConfirmIrreversible, () => !IsBusy);
        OpenAccountCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(".."), OnNavigationErrorAsync);
        _listHeader = new PrivacyListSection(this);
        _listFooter = new PrivacyListSection(this);
        _headerLayout = BuildHeaderLayout();
        _footerLayout = BuildFooterLayout();
        PropertyChanged += OnOwnPropertyChanged;
    }

    // ===================== Cabecera y pie de la lista =====================

    /// <summary>
    /// Cabecera de la lista de bloqueados (todo lo que va antes de ella). Es un objeto nuevo cada vez que cambia algo que
    /// altera su tamaño (<see cref="BuildHeaderLayout"/>): la CollectionView vuelve a crearla desde la plantilla y la mide
    /// con su contenido. Una cabecera fija que solo oculta o muestra partes no se vuelve a medir y deja huecos.
    /// </summary>
    public PrivacyListSection ListHeader
    {
        get => _listHeader;
        private set => SetProperty(ref _listHeader, value);
    }

    /// <summary>
    /// Pie de la lista: qué datos guarda el servidor y eliminar la cuenta. Igual que <see cref="ListHeader"/>, pero solo
    /// cambia con lo que altera su tamaño (no al escribir la contraseña, para no perder el foco del campo).
    /// </summary>
    public PrivacyListSection ListFooter
    {
        get => _listFooter;
        private set => SetProperty(ref _listFooter, value);
    }

    /// <summary>
    /// Lo que cambia el tamaño de la cabecera: solo su estructura (qué secciones se ven) y el texto de «Necesitas una
    /// cuenta». Nunca cambia con una operación: el indicador de carga, los errores y los avisos van en una fila fija encima
    /// de la lista, y el detalle del interruptor reserva el alto de sus dos textos. Así, cambiar un interruptor o desbloquear
    /// no recrea la cabecera (ni sus interruptores, ni el foco del lector de pantalla, ni la posición de la lista). Usa
    /// <see cref="BaseViewModel.IsEmpty"/> y no <see cref="BaseViewModel.ShowEmptyState"/>, que depende de IsBusy.
    /// </summary>
    internal string BuildHeaderLayout() => string.Join(LayoutSeparator, ShowContent, RequiresSignIn, SignInMessage, HasPrivacy,
        ShowPrivacyUnknown, IsEmpty, ShowBlockedUnknown);

    /// <summary>Lo que cambia el tamaño del pie.</summary>
    internal string BuildFooterLayout() => string.Join(LayoutSeparator, ShowContent, DeletePasswordError, DeleteError);

    private const char LayoutSeparator = '\u001f';

    /// <summary>
    /// Tras cualquier cambio, compara la forma de la cabecera y del pie. Con contexto de UI la sustitución se aplaza al
    /// siguiente ciclo (y se agrupa): así no se destruye un interruptor mientras se procesa su propio cambio.
    /// </summary>
    private void OnOwnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ListHeader) or nameof(ListFooter) || _sectionsRefreshPending) return;
        var context = SynchronizationContext.Current;
        if (context is null)
        {
            RefreshSections();
            return;
        }
        _sectionsRefreshPending = true;
        context.Post(static state =>
        {
            var vm = (PrivacyViewModel)state!;
            vm._sectionsRefreshPending = false;
            vm.RefreshSections();
        }, this);
    }

    private void RefreshSections()
    {
        var header = BuildHeaderLayout();
        if (header != _headerLayout)
        {
            _headerLayout = header;
            ListHeader = new PrivacyListSection(this);
        }
        var footer = BuildFooterLayout();
        if (footer != _footerLayout)
        {
            _footerLayout = footer;
            ListFooter = new PrivacyListSection(this);
        }
    }

    // ===================== Estado general =====================

    /// <summary>No hay sesión de cuenta (o caducó): se muestra la tarjeta que lleva a «Cuenta» en lugar del contenido.</summary>
    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) NotifyState(); }
    }

    /// <summary>Por qué hace falta entrar: sin cuenta, sesión caducada o sesión cerrada con la pantalla abierta.</summary>
    public string SignInMessage
    {
        get => _signInMessage;
        private set => SetProperty(ref _signInMessage, value);
    }

    /// <summary>Secciones de la pantalla: tras el primer intento de carga y con sesión.</summary>
    public bool ShowContent => _attempted && !RequiresSignIn;

    /// <summary>Sin operación en curso: botones de la lista, interruptor y formulario de eliminación utilizables.</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>Indicador de carga: ocupado salvo mientras se espera una confirmación del usuario.</summary>
    public bool ShowBusyIndicator => IsBusy && !_awaitingConfirmation;

    public string BusyDescription
    {
        get => _busyDescription;
        private set => SetProperty(ref _busyDescription, value);
    }

    /// <summary>Algún dato mostrado es la última copia conocida porque el servidor no respondió.</summary>
    public string? StaleNotice
    {
        get => _staleNotice;
        private set { if (SetProperty(ref _staleNotice, value)) OnPropertyChanged(nameof(HasStaleNotice)); }
    }

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    // ===================== Aceptar solicitudes nuevas =====================

    /// <summary>Se conoce el ajuste (del servidor o la última copia): se muestra el interruptor.</summary>
    public bool HasPrivacy => ShowContent && _privacy is not null;

    /// <summary>No se ha podido consultar el ajuste y no hay copia anterior.</summary>
    public bool ShowPrivacyUnknown => ShowContent && _privacy is null;

    /// <summary>
    /// Interruptor «Aceptar solicitudes nuevas». Cambiarlo desde la vista lo guarda en el servidor
    /// (<see cref="WhenToggleHandledAsync"/>); si falla, vuelve al último valor confirmado.
    /// </summary>
    public bool AcceptsFriendRequests
    {
        get => _acceptsFriendRequests;
        set
        {
            if (!SetAccepts(value)) return;
            _toggleTask = SaveAcceptsAsync(value);
        }
    }

    /// <summary>El interruptor se puede tocar: ajuste conocido y sin otra operación en curso.</summary>
    public bool CanToggleRequests => HasPrivacy && IsIdle;

    /// <summary>Explicación del valor actual del interruptor.</summary>
    public string AcceptsFriendRequestsDetail => AcceptsFriendRequests
        ? AppResources.Privacy_AcceptRequestsOnDetail
        : AppResources.Privacy_AcceptRequestsOffDetail;

    /// <summary>
    /// Interruptor «Compartir automáticamente los logros nuevos» (apagado por defecto). Cambiarlo desde la vista lo guarda
    /// en el servidor (<see cref="WhenToggleHandledAsync"/>); si falla, vuelve al último valor confirmado. Nunca publica
    /// nada anterior.
    /// </summary>
    public bool AutoShareAchievements
    {
        get => _autoShareAchievements;
        set
        {
            if (!SetProperty(ref _autoShareAchievements, value)) return;
            _toggleTask = SaveAutoShareAsync(achievements: value, weeklyGoals: null);
        }
    }

    /// <summary>
    /// Interruptor «Compartir automáticamente las metas semanales cumplidas» (apagado por defecto; solo los minutos de la
    /// meta global). Mismo comportamiento que <see cref="AutoShareAchievements"/>.
    /// </summary>
    public bool AutoShareWeeklyGoals
    {
        get => _autoShareWeeklyGoals;
        set
        {
            if (!SetProperty(ref _autoShareWeeklyGoals, value)) return;
            _toggleTask = SaveAutoShareAsync(achievements: null, weeklyGoals: value);
        }
    }

    /// <summary>Fallo al guardar el ajuste.</summary>
    public string? PrivacyError
    {
        get => _privacyError;
        private set { if (SetProperty(ref _privacyError, value)) OnPropertyChanged(nameof(HasPrivacyError)); }
    }

    public bool HasPrivacyError => !string.IsNullOrEmpty(PrivacyError);

    /// <summary>Confirmación del ajuste guardado.</summary>
    public string? PrivacyNotice
    {
        get => _privacyNotice;
        private set { if (SetProperty(ref _privacyNotice, value)) OnPropertyChanged(nameof(HasPrivacyNotice)); }
    }

    public bool HasPrivacyNotice => !string.IsNullOrEmpty(PrivacyNotice);

    // ===================== Cuentas bloqueadas =====================

    /// <summary>Cuentas bloqueadas, de la más reciente a la más antigua.</summary>
    public ObservableCollection<BlockedEntry> Blocked { get; } = [];

    /// <summary>No se ha podido consultar la lista y no hay copia anterior.</summary>
    public bool ShowBlockedUnknown => ShowContent && !_blockedLoaded;

    /// <summary>Lista consultada y sin cuentas bloqueadas.</summary>
    public override bool IsEmpty => ShowContent && _blockedLoaded && Blocked.Count == 0;

    // ===================== Eliminar cuenta =====================

    /// <summary>Contraseña para eliminar la cuenta. Solo vive mientras se escribe: se borra al salir de la página.</summary>
    public string DeletePassword
    {
        get => _deletePassword;
        set => SetProperty(ref _deletePassword, value ?? string.Empty);
    }

    public string? DeletePasswordError
    {
        get => _deletePasswordError;
        private set { if (SetProperty(ref _deletePasswordError, value)) OnPropertyChanged(nameof(HasDeletePasswordError)); }
    }

    public bool HasDeletePasswordError => !string.IsNullOrEmpty(DeletePasswordError);

    /// <summary>Casilla «Entiendo que no se puede deshacer».</summary>
    public bool ConfirmIrreversible
    {
        get => _confirmIrreversible;
        set { if (SetProperty(ref _confirmIrreversible, value) && value && DeleteError == ConfirmIrreversibleRequiredMessage) DeleteError = null; }
    }

    /// <summary>Fallo de la eliminación (sin conexión, demasiados intentos, casilla sin marcar…).</summary>
    public string? DeleteError
    {
        get => _deleteError;
        private set { if (SetProperty(ref _deleteError, value)) OnPropertyChanged(nameof(HasDeleteError)); }
    }

    public bool HasDeleteError => !string.IsNullOrEmpty(DeleteError);

    // ===================== Comandos =====================

    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Desbloquea tras confirmar (no restaura la amistad).</summary>
    public AsyncRelayCommand<BlockedEntry> UnblockCommand { get; }
    /// <summary>Valida contraseña y casilla, confirma y elimina la cuenta; al terminar vuelve a «Cuenta» con un aviso.</summary>
    public AsyncRelayCommand DeleteAccountCommand { get; }
    /// <summary>Marca o desmarca la casilla al tocar su texto.</summary>
    public RelayCommand ToggleConfirmIrreversibleCommand { get; }
    /// <summary>Vuelve a «Cuenta» (la pantalla desde la que se abre Privacidad).</summary>
    public AsyncRelayCommand OpenAccountCommand { get; }

    // ===================== Ciclo de vida =====================

    /// <summary>
    /// Al aparecer la página: escucha los cambios de cuenta y carga el ajuste y la lista. Si la cuenta cambió mientras
    /// la página no estaba visible, borra antes lo mostrado. Si hay una operación en curso, la carga se hace al acabar.
    /// </summary>
    public Task InitializeAsync()
    {
        _uiContext = SynchronizationContext.Current;
        _isVisible = true;
        _account.AccountChanged -= OnAccountChanged;
        _account.AccountChanged += OnAccountChanged;
        if (_attempted && _account.CurrentAccountId != _shownAccountId) ResetForAccountChange();
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return Task.CompletedTask;
        }
        return RunAsync(LoadAsync, LoadingDescription);
    }

    /// <summary>Al salir de la página: deja de escuchar la cuenta, cancela la operación en curso y borra la contraseña.</summary>
    public void Suspend()
    {
        _isVisible = false;
        _reloadWhenIdle = false;
        _account.AccountChanged -= OnAccountChanged;
        _operationCts?.Cancel();
        DeletePassword = string.Empty;
        PrivacyNotice = null;
    }

    /// <summary>Espera a que termine el guardado lanzado por el último cambio del interruptor (para tests).</summary>
    internal Task WhenToggleHandledAsync() => _toggleTask;

    /// <summary>Espera a que termine la recarga lanzada por el último cambio de cuenta (para tests).</summary>
    internal Task WhenAccountChangeHandledAsync() => _accountChangeTask;

    private void OnAccountChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleAccountChanged();
        else context.Post(static state => ((PrivacyViewModel)state!).HandleAccountChanged(), this);
    }

    private void HandleAccountChanged()
    {
        // La propia eliminación cierra la sesión: su resultado lo gestiona DeleteAccountAsync.
        if (!_isVisible || _deleting || _deleted) return;
        var signedOutMessage = RequiresSignIn ? SignInMessage : SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            _reloadWhenIdle = false;
            ShowSignInRequired(signedOutMessage);
            return;
        }
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return;
        }
        _accountChangeTask = RunAsync(LoadAsync, LoadingDescription);
    }

    // ===================== Operaciones =====================

    /// <summary>
    /// Ejecuta una operación con su propio <see cref="CancellationTokenSource"/>. Nunca lanza. Con
    /// <paramref name="confirm"/>, la confirmación se pide ya ocupado (sin indicador de carga). Si se pidió una recarga
    /// y la página sigue visible, la hace al final.
    /// </summary>
    private async Task RunAsync(Func<CancellationToken, Task> operation, string busyDescription, Func<Task<bool>>? confirm = null)
    {
        if (IsBusy) return;
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        BusyDescription = busyDescription;
        SetBusy(true, awaitingConfirmation: confirm is not null);
        try
        {
            var confirmed = true;
            if (confirm is not null)
            {
                confirmed = await confirm();
                SetBusy(true);
            }
            if (confirmed && !cts.IsCancellationRequested) await operation(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Operación de privacidad cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en la pantalla de privacidad.");
            if (!cts.IsCancellationRequested) ErrorMessage = UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        if (_reloadWhenIdle && _isVisible && !_deleted)
        {
            _reloadWhenIdle = false;
            await RunAsync(LoadAsync, LoadingDescription);
        }
    }

    /// <summary>Ajuste y lista en paralelo; un fallo conserva lo ya mostrado (o la copia del servicio) con un aviso.</summary>
    private async Task LoadAsync(CancellationToken token)
    {
        var generation = _generation;
        ErrorMessage = null;
        PrivacyError = null;
        var privacyTask = _friends.GetPrivacyAsync(token);
        var blockedTask = _friends.GetBlockedAsync(token);
        await Task.WhenAll(privacyTask, blockedTask);
        var privacy = await privacyTask;
        var blocked = await blockedTask;
        if (IsStale(generation, token))
        {
            KeepSessionExpiredReason(privacy);
            KeepSessionExpiredReason(blocked);
            return;
        }
        if (HandleAccountFailure(privacy) || HandleAccountFailure(blocked)) return;
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();

        if (privacy.Value is { } settings) ApplyPrivacy(settings);
        if (blocked.Value is { } list) ApplyBlocked(list);
        var stale = (!privacy.IsSuccess && _privacy is not null) || (!blocked.IsSuccess && _blockedLoaded);
        StaleNotice = stale ? StaleDataNotice : null;

        FriendsResult? failure = !privacy.IsSuccess ? privacy : !blocked.IsSuccess ? blocked : null;
        if (failure is null) return;
        ErrorMessage = DescribeFailure(failure);
        _announcer.Announce(ErrorMessage);
    }

    private void ApplyPrivacy(PrivacySettings settings)
    {
        _privacy = settings;
        SetAccepts(settings.AcceptsFriendRequests);
        SetAutoShare(settings.AutoShareAchievements, settings.AutoShareWeeklyGoals);
        OnPropertyChanged(nameof(HasPrivacy));
        OnPropertyChanged(nameof(ShowPrivacyUnknown));
        OnPropertyChanged(nameof(CanToggleRequests));
    }

    /// <summary>Sustituye la lista solo si cambia (un Reset hace saltar la lista al principio).</summary>
    private void ApplyBlocked(IReadOnlyList<BlockedAccountItem> items)
    {
        var zone = _time.LocalTimeZone;
        var entries = items.Select(item => new BlockedEntry(item, zone)).ToList();
        if (entries.Count != Blocked.Count || entries.Where((e, i) => !e.HasSameContent(Blocked[i])).Any())
        {
            Blocked.Clear();
            foreach (var entry in entries) Blocked.Add(entry);
        }
        _blockedLoaded = true;
        OnPropertyChanged(nameof(ShowBlockedUnknown));
        NotifyEmptyChanged();
    }

    /// <summary>Cambia el valor mostrado sin guardarlo. Devuelve true si cambió.</summary>
    private bool SetAccepts(bool value)
    {
        if (!SetProperty(ref _acceptsFriendRequests, value, nameof(AcceptsFriendRequests))) return false;
        OnPropertyChanged(nameof(AcceptsFriendRequestsDetail));
        return true;
    }

    /// <summary>Guarda el valor del interruptor. Si no se confirma, el interruptor vuelve al último valor confirmado.</summary>
    private async Task SaveAcceptsAsync(bool value)
    {
        if (_privacy is null || IsBusy || !ShowContent)
        {
            if (_privacy is { } known) SetAccepts(known.AcceptsFriendRequests);
            return;
        }
        if (_privacy.AcceptsFriendRequests == value) return;
        PrivacyError = null;
        PrivacyNotice = null;
        ErrorMessage = null;
        var generation = _generation;
        await RunAsync(async token =>
        {
            var result = await _friends.SetAcceptsFriendRequestsAsync(value, token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess && result.Value is { } settings)
            {
                ApplyPrivacy(settings);
                PrivacyNotice = settings.AcceptsFriendRequests ? RequestsOpenNotice : RequestsClosedNotice;
                _announcer.Announce(PrivacyNotice);
            }
            else
            {
                PrivacyError = DescribeFailure(result);
                _announcer.Announce(PrivacyError);
            }
        }, SavingDescription);
        // Fallo, cancelación o error inesperado: el interruptor vuelve al valor confirmado.
        if (!IsBusy && _privacy is { } confirmed) SetAccepts(confirmed.AcceptsFriendRequests);
    }

    /// <summary>Cambia los interruptores de compartir automático sin guardarlos.</summary>
    private void SetAutoShare(bool achievements, bool weeklyGoals)
    {
        SetProperty(ref _autoShareAchievements, achievements, nameof(AutoShareAchievements));
        SetProperty(ref _autoShareWeeklyGoals, weeklyGoals, nameof(AutoShareWeeklyGoals));
    }

    /// <summary>
    /// Guarda uno de los interruptores de compartir automático (el otro va como null: sin cambio). Si no se confirma,
    /// los interruptores vuelven al último valor confirmado.
    /// </summary>
    private async Task SaveAutoShareAsync(bool? achievements, bool? weeklyGoals)
    {
        if (_privacy is null || IsBusy || !ShowContent)
        {
            // Sin ajuste confirmado no se guarda nada: el interruptor vuelve a su valor por defecto (apagado).
            if (_privacy is { } known) SetAutoShare(known.AutoShareAchievements, known.AutoShareWeeklyGoals);
            else SetAutoShare(false, false);
            return;
        }
        if ((achievements is null || achievements == _privacy.AutoShareAchievements) &&
            (weeklyGoals is null || weeklyGoals == _privacy.AutoShareWeeklyGoals)) return;
        PrivacyError = null;
        PrivacyNotice = null;
        ErrorMessage = null;
        var generation = _generation;
        await RunAsync(async token =>
        {
            var result = await _friends.SetAutoShareAsync(achievements, weeklyGoals, token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess && result.Value is { } settings)
            {
                ApplyPrivacy(settings);
                PrivacyNotice = achievements is not null
                    ? settings.AutoShareAchievements ? AutoShareAchievementsOnNotice : AutoShareAchievementsOffNotice
                    : settings.AutoShareWeeklyGoals ? AutoShareWeeklyGoalsOnNotice : AutoShareWeeklyGoalsOffNotice;
                _announcer.Announce(PrivacyNotice);
            }
            else
            {
                PrivacyError = DescribeFailure(result);
                _announcer.Announce(PrivacyError);
            }
        }, SavingDescription);
        if (!IsBusy && _privacy is { } confirmed) SetAutoShare(confirmed.AutoShareAchievements, confirmed.AutoShareWeeklyGoals);
    }

    private async Task UnblockAsync(BlockedEntry? entry)
    {
        if (entry is null || IsBusy || !ShowContent) return;
        var generation = _generation;
        ErrorMessage = null;
        await RunAsync(async token =>
        {
            var result = await _friends.UnblockAsync(entry.AccountId, token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess)
            {
                var shown = Blocked.FirstOrDefault(b => b.AccountId == entry.AccountId);
                if (shown is not null) Blocked.Remove(shown);
                NotifyEmptyChanged();
                _announcer.Announce(string.Format(CultureInfo.CurrentCulture, AppResources.Privacy_UnblockedAnnouncement,
                    entry.DisplayName));
            }
            else await _dialogs.ShowAlertAsync(UnblockFailedTitle, DescribeFailure(result));
        }, UnblockingDescription, () => _dialogs.ConfirmAsync(UnblockTitle, BuildUnblockMessage(entry), UnblockAccept));
    }

    /// <summary>Qué pasa al desbloquear.</summary>
    internal static string BuildUnblockMessage(BlockedEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Privacy_UnblockMessage, entry.DisplayName);

    /// <summary>
    /// Comprueba contraseña y casilla en local, pide la confirmación final y elimina la cuenta. Con éxito, borra lo
    /// mostrado, avisa y vuelve a «Cuenta», que ya aparece sin sesión.
    /// </summary>
    private async Task DeleteAccountAsync()
    {
        if (IsBusy || !ShowContent) return;
        DeletePasswordError = null;
        DeleteError = null;
        if (DeletePassword.Length == 0)
        {
            DeletePasswordError = PasswordRequiredMessage;
            _announcer.Announce(PasswordRequiredMessage);
            return;
        }
        if (!ConfirmIrreversible)
        {
            DeleteError = ConfirmIrreversibleRequiredMessage;
            _announcer.Announce(ConfirmIrreversibleRequiredMessage);
            return;
        }
        var generation = _generation;
        await RunAsync(async token =>
        {
            AccountResult result;
            _deleting = true;
            try
            {
                result = await _accounts.DeleteAccountAsync(DeletePassword, token);
            }
            finally
            {
                _deleting = false;
            }
            if (result.IsSuccess)
            {
                await CompleteDeletionAsync();
                return;
            }
            if (IsStale(generation, token)) return;
            ApplyDeleteFailure(result);
        }, DeletingDescription, () => _dialogs.ConfirmAsync(DeleteTitle, DeleteMessage, DeleteAccept));
    }

    /// <summary>La sesión local ya está cerrada: se olvida todo lo mostrado y, si la página sigue visible, se vuelve a «Cuenta».</summary>
    private async Task CompleteDeletionAsync()
    {
        _deleted = true;
        _reloadWhenIdle = false;
        ResetForAccountChange();
        if (!_isVisible) return;
        _announcer.Announce(DeletedTitle);
        await _dialogs.ShowAlertAsync(DeletedTitle, DeletedMessage);
        try
        {
            await _navigation.GoToAsync("..");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo volver a la cuenta tras eliminarla.");
            ShowSignInRequired(NotSignedInMessage);
        }
    }

    private void ApplyDeleteFailure(AccountResult result)
    {
        switch (result.Status)
        {
            case AccountResultStatus.ValidationFailed:
                DeletePasswordError = result.FieldErrors
                    .FirstOrDefault(e => string.Equals(e.Key, AccountFields.Password, StringComparison.OrdinalIgnoreCase))
                    .Value?.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? CheckDataMessage;
                _announcer.Announce(DeletePasswordError);
                break;
            case AccountResultStatus.InvalidPassword:
                DeletePasswordError = InvalidPasswordMessage;
                _announcer.Announce(InvalidPasswordMessage);
                break;
            case AccountResultStatus.NotSignedIn:
                ResetForAccountChange();
                ShowSignInRequired(NotSignedInMessage);
                break;
            case AccountResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(SessionExpiredMessage);
                break;
            default:
                DeleteError = DescribeDeleteFailure(result);
                _announcer.Announce(DeleteError);
                break;
        }
    }

    // ===================== Estados y mensajes =====================

    /// <summary>Mensaje para un fallo del ajuste, la lista o el desbloqueo (los de Amigos, con los de red adaptados).</summary>
    internal static string DescribeFailure(FriendsResult result) => result.Status switch
    {
        FriendsResultStatus.NotSignedIn => NotSignedInMessage,
        FriendsResultStatus.SessionExpired => SessionExpiredMessage,
        FriendsResultStatus.NoNetwork => NoNetworkMessage,
        FriendsResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        _ => FriendsViewModel.DescribeFailure(result)
    };

    /// <summary>Mensaje para un fallo de la eliminación que no va junto a la contraseña.</summary>
    internal static string DescribeDeleteFailure(AccountResult result) => result.Status switch
    {
        AccountResultStatus.InvalidPassword => InvalidPasswordMessage,
        AccountResultStatus.NoNetwork => DeleteNoNetworkMessage,
        AccountResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        _ => AccountViewModel.DescribeFailure(result)
    };

    private bool HandleAccountFailure(FriendsResult result)
    {
        switch (result.Status)
        {
            case FriendsResultStatus.NotSignedIn:
                ResetForAccountChange();
                ShowSignInRequired(NotSignedInMessage);
                return true;
            case FriendsResultStatus.SessionExpired:
                ResetForAccountChange();
                ShowSignInRequired(SessionExpiredMessage);
                return true;
            case FriendsResultStatus.AccountChanged:
                ResetForAccountChange();
                _reloadWhenIdle = true;
                return true;
            default:
                return false;
        }
    }

    private bool IsStale(int generation, CancellationToken token) =>
        token.IsCancellationRequested || generation != _generation;

    private bool IsDiscarded(int generation, CancellationToken token, FriendsResult result)
    {
        if (!IsStale(generation, token)) return HandleAccountFailure(result);
        KeepSessionExpiredReason(result);
        return true;
    }

    private void KeepSessionExpiredReason(FriendsResult result)
    {
        if (result.Status == FriendsResultStatus.SessionExpired && RequiresSignIn && _account.CurrentAccountId is null)
            SignInMessage = SessionExpiredMessage;
    }

    /// <summary>Olvida todo lo mostrado de la cuenta anterior y descarta las respuestas en curso.</summary>
    private void ResetForAccountChange()
    {
        _generation++;
        _shownAccountId = null;
        _privacy = null;
        _blockedLoaded = false;
        Blocked.Clear();
        SetAccepts(true);
        SetAutoShare(false, false);
        StaleNotice = null;
        PrivacyError = null;
        PrivacyNotice = null;
        ErrorMessage = null;
        DeletePassword = string.Empty;
        DeletePasswordError = null;
        DeleteError = null;
        ConfirmIrreversible = false;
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

    private void SetBusy(bool busy, bool awaitingConfirmation = false)
    {
        _awaitingConfirmation = busy && awaitingConfirmation;
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(ShowBusyIndicator));
        OnPropertyChanged(nameof(CanToggleRequests));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        DeleteAccountCommand.NotifyCanExecuteChanged();
        ToggleConfirmIrreversibleCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(HasPrivacy));
        OnPropertyChanged(nameof(ShowPrivacyUnknown));
        OnPropertyChanged(nameof(CanToggleRequests));
        OnPropertyChanged(nameof(ShowBlockedUnknown));
        NotifyEmptyChanged();
        NotifyCommands();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la pantalla de privacidad.");
        ErrorMessage = UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo volver a la cuenta desde Privacidad.");
        ErrorMessage = NavigationFailedMessage;
        return Task.CompletedTask;
    }
}

/// <summary>Fila de la lista de cuentas bloqueadas.</summary>
public sealed class BlockedEntry
{
    public BlockedEntry(BlockedAccountItem item, TimeZoneInfo zone)
    {
        AccountId = item.AccountId;
        DisplayName = FriendEntry.NameOrDefault(item.DisplayName);
        var culture = CultureInfo.CurrentCulture;
        var date = TimeZoneInfo.ConvertTime(item.BlockedAtUtc, zone).ToString(AppResources.Common_DateLongFormat, culture);
        Detail = string.Format(culture, AppResources.Privacy_BlockedOn, date);
    }

    public Guid AccountId { get; }
    public string DisplayName { get; }
    /// <summary>«Bloqueo del 3 de noviembre de 2026».</summary>
    public string Detail { get; }
    /// <summary>Descripción única de la fila para lectores de pantalla.</summary>
    public string Description => $"{DisplayName}. {Detail}.";
    public string UnblockDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Privacy_UnblockDescription, DisplayName);

    internal bool HasSameContent(BlockedEntry other) =>
        AccountId == other.AccountId && DisplayName == other.DisplayName && Detail == other.Detail;
}

/// <summary>
/// Cabecera o pie de la lista de «Privacidad». Solo lleva el ViewModel (la plantilla enlaza con sus propiedades); cada
/// instancia nueva hace que la CollectionView vuelva a crear y medir la sección.
/// </summary>
public sealed class PrivacyListSection(PrivacyViewModel viewModel)
{
    public PrivacyViewModel ViewModel { get; } = viewModel;
}
