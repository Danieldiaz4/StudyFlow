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
/// ViewModel de <c>FriendsPage</c> («Amigos»): código de invitación propio, añadir amigos con un código, solicitudes
/// recibidas y enviadas y lista de amigos. Necesita cuenta y servidor; sin sesión, explica que hace falta una cuenta y
/// lleva a «Cuenta».
/// <para>
/// Carga en <see cref="InitializeAsync"/>: primero la caché en memoria del servicio (si la hay) y después el servidor.
/// Una operación a la vez (<see cref="BaseViewModel.IsBusy"/>); si la página desaparece, se cancela y su resultado no se
/// aplica. Mientras la página está visible escucha <see cref="IAuthenticatedApiCaller.AccountChanged"/>: al cambiar o
/// cerrarse la sesión se borran los datos mostrados y nunca se aplica una respuesta de la cuenta anterior.
/// </para>
/// </summary>
public sealed class FriendsViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Amigos» de Mi perfil, solo con sesión).</summary>
    public const string Route = "amigos";

    // Mensajes por estado del servicio.
    public static string UnexpectedErrorMessage => CommonMessages.UnexpectedErrorMessage;
    public static string CheckDataMessage => CommonMessages.CheckDataMessage;
    public static string CheckCodeMessage => AppResources.Friends_CheckCode;
    public static string NotSignedInMessage => AppResources.Friends_NotSignedIn;
    public static string SessionExpiredMessage => AppResources.Friends_SessionExpired;
    public static string SignedOutMessage => AppResources.Friends_SignedOut;
    public static string StorageFailedMessage => CommonMessages.StorageFailedMessage;
    public static string AccountChangedMessage => AppResources.Friends_AccountChanged;
    public static string NoNetworkMessage => AppResources.Friends_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.Friends_ServerNotConfigured;
    public static string ServerUnavailableMessage => CommonMessages.ServerUnavailableMessage;
    public static string InvitationInvalidMessage => AppResources.Friends_InvitationInvalid;
    public static string OwnInvitationMessage => AppResources.Friends_OwnInvitation;
    public static string AlreadyFriendsMessage => AppResources.Friends_AlreadyFriends;
    public static string RequestAlreadyPendingMessage => AppResources.Friends_RequestAlreadyPending;
    public static string FriendLimitReachedMessage => AppResources.Friends_FriendLimitReached;
    public static string RequestLimitReachedMessage => AppResources.Friends_RequestLimitReached;
    public static string RequestNotFoundMessage => AppResources.Friends_RequestNotFound;
    public static string BlockedByAccountMessage => AppResources.Friends_BlockedByAccount;
    public static string AccountBlockedMessage => AppResources.Friends_AccountBlocked;
    public static string RequestsClosedMessage => AppResources.Friends_RequestsClosed;
    public static string AccountNotFoundMessage => AppResources.Friends_AccountNotFound;
    public static string BlockLimitReachedMessage => AppResources.Friends_BlockLimitReached;
    public static string ReportLimitReachedMessage => AppResources.Friends_ReportLimitReached;
    public static string ProfileNavigationFailedMessage => AppResources.Friends_ProfileNavigationFailed;

    // Código de invitación.
    public static string CopyFailedMessage => AppResources.Friends_CopyFailed;
    public static string ShareFailedMessage => AppResources.Friends_ShareFailed;
    public static string CopiedNotice => AppResources.Friends_CopiedNotice;
    public static string CreatedNotice => AppResources.Friends_CreatedNotice;
    public static string RegeneratedNotice => AppResources.Friends_RegeneratedNotice;
    public static string RevokedNotice => AppResources.Friends_RevokedNotice;
    public static string ShareTitle => AppResources.Friends_ShareTitle;
    public static string RegenerateTitle => AppResources.Friends_RegenerateTitle;
    public static string RegenerateMessage => AppResources.Friends_RegenerateMessage;
    public static string RegenerateAccept => AppResources.Friends_RegenerateAccept;
    public static string RevokeTitle => AppResources.Friends_RevokeTitle;
    public static string RevokeMessage => AppResources.Friends_RevokeMessage;
    public static string RevokeAccept => AppResources.Friends_Revoke;

    // Solicitudes y amigos.
    public static string RemoveTitle => AppResources.Friends_RemoveTitle;
    public static string RemoveAccept => AppResources.Friends_Remove;
    public static string RequestGoneTitle => AppResources.Friends_RequestGoneTitle;
    public static string AcceptFailedTitle => AppResources.Friends_AcceptFailedTitle;
    public static string RejectFailedTitle => AppResources.Friends_RejectFailedTitle;
    public static string CancelFailedTitle => AppResources.Friends_CancelFailedTitle;
    public static string RemoveFailedTitle => AppResources.Friends_RemoveFailedTitle;

    // Bloquear y reportar (hoja «Más» de cada fila).
    public static string BlockAction => AppResources.Friends_Block;
    public static string ReportAction => AppResources.Friends_Report;
    public static string BlockTitle => AppResources.Friends_BlockTitle;
    public static string BlockAccept => AppResources.Friends_Block;
    public static string BlockFailedTitle => AppResources.Friends_BlockFailedTitle;
    public static string ReportFailedTitle => AppResources.Friends_ReportFailedTitle;
    public static string ReportCommentTitle => AppResources.Friends_ReportCommentTitle;
    public static string ReportSendAccept => AppResources.Friends_ReportSendAccept;
    public static string ReportSentTitle => AppResources.Friends_ReportSentTitle;
    public static string NotNowText => AppResources.Friends_NotNow;
    public static string CancelText => AppResources.Common_Cancel;
    public static string BlockingDescription => AppResources.Friends_Blocking;
    public static string ReportingDescription => AppResources.Friends_Reporting;

    // Descripciones accesibles del indicador de carga.
    public static string LoadingDescription => AppResources.Friends_Loading;
    public static string CreatingCodeDescription => AppResources.Friends_CreatingCode;
    public static string RevokingCodeDescription => AppResources.Friends_RevokingCode;
    public static string SendingDescription => AppResources.Friends_Sending;
    public static string UpdatingDescription => AppResources.Friends_Updating;

    private readonly IFriendsService _friends;
    private readonly IAuthenticatedApiCaller _account;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IShare _share;
    private readonly IClipboard _clipboard;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<FriendsViewModel> _logger;
    private readonly TimeProvider _time;

    private SynchronizationContext? _uiContext;
    private CancellationTokenSource? _operationCts;
    private Task _accountChangeTask = Task.CompletedTask;
    private int _generation;
    private bool _isVisible;
    private bool _reloadWhenIdle;
    private bool _attempted;
    private bool _awaitingConfirmation;
    private Guid? _shownAccountId;
    private FriendsSummary? _summary;
    private InvitationState? _invitation;
    private bool _requiresSignIn;
    private string _signInMessage = NotSignedInMessage;
    private string _busyDescription = LoadingDescription;
    private string _friendCode = string.Empty;
    private string? _friendCodeError;
    private string? _friendCodeNotice;
    /// <summary>Solicitud de la que habla <see cref="FriendCodeNotice"/> («Solicitud enviada a…»), si se conoce.</summary>
    private Guid? _friendCodeNoticeRequestId;
    /// <summary>Cuenta a la que se envió la solicitud del aviso: si ya es amistad, el aviso sobra.</summary>
    private Guid? _friendCodeNoticeAccountId;
    private string? _invitationError;
    private string? _invitationNotice;
    private string? _staleNotice;
    private FriendsListFooter _listFooter = FriendsListFooter.Empty;

    /// <summary>La persona de la cabecera (avatar de 44 en móvil). Opcional en los tests.</summary>
    public UserAvatarModel? CurrentUser { get; }
    /// <summary>Pestañas superiores de Juntos (solo se ven en escritorio).</summary>
    public TogetherTabsModel TogetherTabs { get; }

    /// <param name="time">Reloj y zona horaria de las fechas mostradas; por defecto, los del sistema.</param>
    public FriendsViewModel(IFriendsService friends, IAuthenticatedApiCaller account, IDialogService dialogs,
        INavigationService navigation, IShare share, IClipboard clipboard, IAccessibilityAnnouncer announcer,
        ILogger<FriendsViewModel> logger, TimeProvider? time = null,
        UserAvatarModel? currentUser = null)
    {
        CurrentUser = currentUser;
        TogetherTabs = new TogetherTabsModel(navigation, Route, OnTabNavigationErrorAsync);
        _friends = friends;
        _account = account;
        _dialogs = dialogs;
        _navigation = navigation;
        _share = share;
        _clipboard = clipboard;
        _announcer = announcer;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(token => LoadAsync(cacheFirst: false, token), LoadingDescription),
            OnUnexpectedErrorAsync, () => !IsBusy && !RequiresSignIn);
        CreateInvitationCommand = new AsyncRelayCommand(CreateInvitationAsync, OnUnexpectedErrorAsync, () => CanUseNetwork);
        RevokeInvitationCommand = new AsyncRelayCommand(RevokeInvitationAsync, OnUnexpectedErrorAsync,
            () => CanUseNetwork && IsInvitationActive);
        CopyCodeCommand = new AsyncRelayCommand(CopyCodeAsync, OnUnexpectedErrorAsync, () => !IsBusy && HasInvitationCode);
        ShareCodeCommand = new AsyncRelayCommand(ShareCodeAsync, OnUnexpectedErrorAsync, () => !IsBusy && HasInvitationCode);
        SendRequestCommand = new AsyncRelayCommand(SendRequestAsync, OnUnexpectedErrorAsync, () => CanUseNetwork);
        AcceptCommand = new AsyncRelayCommand<FriendEntry>(AcceptAsync, OnUnexpectedErrorAsync);
        RejectCommand = new AsyncRelayCommand<FriendEntry>(RejectAsync, OnUnexpectedErrorAsync);
        CancelRequestCommand = new AsyncRelayCommand<FriendEntry>(CancelRequestAsync, OnUnexpectedErrorAsync);
        RemoveFriendCommand = new AsyncRelayCommand<FriendEntry>(RemoveFriendAsync, OnUnexpectedErrorAsync);
        MoreActionsCommand = new AsyncRelayCommand<FriendEntry>(ShowMoreActionsAsync, OnUnexpectedErrorAsync);
        BlockCommand = new AsyncRelayCommand<FriendEntry>(BlockAsync, OnUnexpectedErrorAsync);
        ReportCommand = new AsyncRelayCommand<FriendEntry>(ReportAsync, OnUnexpectedErrorAsync);
        OpenAccountCommand = new AsyncRelayCommand<bool>(signIn => AccountViewModel.OpenAsync(_navigation, signIn), OnNavigationErrorAsync);
        OpenProfileCommand = new AsyncRelayCommand<FriendEntry>(OpenProfileAsync, OnProfileNavigationErrorAsync);
    }

    /// <summary>Grupos de la lista, en este orden y solo los que tienen elementos: recibidas, enviadas y amigos.</summary>
    public ObservableCollection<FriendGroup> Groups { get; } = [];

    /// <summary>No hay sesión de cuenta (o caducó): se muestra la tarjeta que lleva a «Cuenta» en lugar del contenido.</summary>
    public bool RequiresSignIn
    {
        get => _requiresSignIn;
        private set { if (SetProperty(ref _requiresSignIn, value)) { NotifyState(); OnPropertyChanged(nameof(IsSessionExpired)); } }
    }

    /// <summary>Por qué hace falta entrar: sin cuenta, sesión caducada o sesión cerrada con la pantalla abierta.</summary>
    public string SignInMessage
    {
        get => _signInMessage;
        private set { if (SetProperty(ref _signInMessage, value)) OnPropertyChanged(nameof(IsSessionExpired)); }
    }

    /// <summary>Hay cuenta pero la sesión caducó: la bienvenida de Juntos pide volver a entrar en vez de crear una cuenta.</summary>
    public bool IsSessionExpired => RequiresSignIn && _signInMessage == SessionExpiredMessage;

    /// <summary>Secciones de la pantalla (código, añadir, listas): tras el primer intento de carga y con sesión.</summary>
    public bool ShowContent => _attempted && !RequiresSignIn;

    /// <summary>Sin operación en curso: los botones de la lista y el campo del código se pueden usar.</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>
    /// Se pueden hacer cambios que necesitan red (enviar o responder solicitudes, crear o revocar el código, eliminar,
    /// bloquear, reportar): sin operación en curso y sin el aviso de datos en caché (§12: se deshabilitan y se dice).
    /// Copiar, compartir el código y ver un perfil no la necesitan.
    /// </summary>
    public bool CanUseNetwork => IsIdle && ShowContent && !HasStaleNotice;

    /// <summary>Indicador de carga: ocupado salvo mientras se espera una confirmación del usuario.</summary>
    public bool ShowBusyIndicator => IsBusy && !_awaitingConfirmation;

    /// <summary>Descripción accesible del indicador de carga según la operación en curso.</summary>
    public string BusyDescription
    {
        get => _busyDescription;
        private set => SetProperty(ref _busyDescription, value);
    }

    /// <summary>Sin amigos ni solicitudes (tras cargar la lista con sesión).</summary>
    public override bool IsEmpty => _summary is not null && ShowContent && Groups.Count == 0;

    public static string NoFriendsYetNote => AppResources.Friends_NoFriendsYetNote;

    /// <summary>Hay solicitudes pero todavía ningún amigo: nota al pie de la lista (<see cref="ListFooter"/>).</summary>
    public bool ShowNoFriendsYet => _summary is { Friends.Count: 0 } && ShowContent && Groups.Count > 0;

    /// <summary>
    /// Todavía sin amigos (lista consultada): el código de invitación es el protagonista de la pantalla (tarjeta Hero en
    /// móvil). Con amigos, o si la lista no se pudo consultar, baja a una tarjeta normal. En escritorio va siempre en el panel.
    /// </summary>
    public bool ShowInvitationHero => _summary is { Friends.Count: 0 } && ShowContent;

    /// <summary>
    /// Pie de la lista. Es un objeto nuevo cada vez que cambia su texto: la CollectionView vuelve a crear el pie desde
    /// la plantilla y lo mide con su contenido. Con un pie fijo cuyo contenido solo se ocultaba o mostraba, el pie no se
    /// volvía a medir y quedaba un hueco entre las solicitudes y «Aún no tienes amigos».
    /// </summary>
    public FriendsListFooter ListFooter
    {
        get => _listFooter;
        private set => SetProperty(ref _listFooter, value);
    }

    /// <summary>«Mostrando los datos de las 18:30; pueden no estar actualizados.» tras un refresco fallido con caché.</summary>
    public string? StaleNotice
    {
        get => _staleNotice;
        private set
        {
            if (!SetProperty(ref _staleNotice, value)) return;
            OnPropertyChanged(nameof(HasStaleNotice));
            NotifyCommands();
        }
    }

    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    // ===================== Código de invitación =====================

    /// <summary>Último estado conocido de la invitación propia, o null si no se ha podido consultar.</summary>
    public InvitationState? Invitation
    {
        get => _invitation;
        private set { if (SetProperty(ref _invitation, value)) NotifyInvitation(); }
    }

    /// <summary>Hay un código vigente (activo y sin caducar según el reloj local).</summary>
    public bool IsInvitationActive =>
        Invitation is { IsActive: true } invitation && (invitation.ExpiresAtUtc is not { } expires || expires > _time.GetUtcNow());

    /// <summary>El código en claro se conoce (se creó en esta ejecución): se muestra con Copiar y Compartir.</summary>
    public bool HasInvitationCode => IsInvitationActive && Invitation!.HasCode;

    /// <summary>Hay un código vigente pero el servidor ya no lo devuelve: se explica y se ofrece crear otro.</summary>
    public bool ShowActiveWithoutCode => ShowContent && IsInvitationActive && !Invitation!.HasCode;

    /// <summary>No hay código vigente: se ofrece «Crear código».</summary>
    public bool ShowNoInvitation => ShowContent && Invitation is not null && !IsInvitationActive;

    /// <summary>No se ha podido consultar el estado del código y no hay copia anterior.</summary>
    public bool ShowInvitationUnknown => ShowContent && Invitation is null;

    /// <summary>«ABCD-EFGH».</summary>
    public string InvitationCode => HasInvitationCode ? FriendRules.FormatInvitationCode(Invitation!.Code!) : string.Empty;

    /// <summary>El código letra a letra para lectores de pantalla: «Tu código: A B C D, E F G H».</summary>
    public string InvitationCodeDescription
    {
        get
        {
            if (!HasInvitationCode) return string.Empty;
            var parts = InvitationCode.Split('-').Select(part => string.Join(' ', part.ToCharArray()));
            return string.Format(CultureInfo.CurrentCulture, AppResources.Friends_InvitationCodeDescription, string.Join(", ", parts));
        }
    }

    /// <summary>«Caduca el sábado 22 de noviembre a las 18:30» (hora local).</summary>
    public string InvitationExpiry => IsInvitationActive && Invitation!.ExpiresAtUtc is { } expires
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Friends_InvitationExpires,
            FormatLocal(expires, AppResources.Friends_InvitationExpiryFormat))
        : string.Empty;

    /// <summary>Fallo de la última operación con el código (crear, revocar, copiar, compartir).</summary>
    public string? InvitationError
    {
        get => _invitationError;
        private set { if (SetProperty(ref _invitationError, value)) OnPropertyChanged(nameof(HasInvitationError)); }
    }

    public bool HasInvitationError => !string.IsNullOrEmpty(InvitationError);

    /// <summary>Confirmación de la última operación con el código («Código copiado.»…).</summary>
    public string? InvitationNotice
    {
        get => _invitationNotice;
        private set { if (SetProperty(ref _invitationNotice, value)) OnPropertyChanged(nameof(HasInvitationNotice)); }
    }

    public bool HasInvitationNotice => !string.IsNullOrEmpty(InvitationNotice);

    // ===================== Añadir amigo =====================

    /// <summary>Código de otra persona tal como se escribe («abcd-efgh», «ABCD EFGH»…); el servicio lo normaliza.</summary>
    public string FriendCode
    {
        get => _friendCode;
        set => SetProperty(ref _friendCode, value ?? string.Empty);
    }

    public string? FriendCodeError
    {
        get => _friendCodeError;
        private set { if (SetProperty(ref _friendCodeError, value)) OnPropertyChanged(nameof(HasFriendCodeError)); }
    }

    public bool HasFriendCodeError => !string.IsNullOrEmpty(FriendCodeError);

    /// <summary>«Solicitud enviada a Ana…».</summary>
    public string? FriendCodeNotice
    {
        get => _friendCodeNotice;
        private set
        {
            // El identificador solo tiene sentido con su aviso: al borrar el aviso se olvida siempre.
            if (value is null)
            {
                _friendCodeNoticeRequestId = null;
                _friendCodeNoticeAccountId = null;
            }
            if (SetProperty(ref _friendCodeNotice, value)) OnPropertyChanged(nameof(HasFriendCodeNotice));
        }
    }

    public bool HasFriendCodeNotice => !string.IsNullOrEmpty(FriendCodeNotice);

    // ===================== Comandos =====================

    /// <summary>Vuelve a pedir la lista y el código al servidor.</summary>
    public AsyncRelayCommand RefreshCommand { get; }
    /// <summary>Crea el código o, si ya hay uno vigente, lo sustituye tras confirmar.</summary>
    public AsyncRelayCommand CreateInvitationCommand { get; }
    public AsyncRelayCommand RevokeInvitationCommand { get; }
    public AsyncRelayCommand CopyCodeCommand { get; }
    public AsyncRelayCommand ShareCodeCommand { get; }
    public AsyncRelayCommand SendRequestCommand { get; }
    public AsyncRelayCommand<FriendEntry> AcceptCommand { get; }
    public AsyncRelayCommand<FriendEntry> RejectCommand { get; }
    public AsyncRelayCommand<FriendEntry> CancelRequestCommand { get; }
    public AsyncRelayCommand<FriendEntry> RemoveFriendCommand { get; }
    /// <summary>Hoja de acciones de una fila (amigo o solicitud): «Bloquear» o «Reportar».</summary>
    public AsyncRelayCommand<FriendEntry> MoreActionsCommand { get; }
    /// <summary>Bloquea la cuenta de la fila tras confirmar (explica el efecto).</summary>
    public AsyncRelayCommand<FriendEntry> BlockCommand { get; }
    /// <summary>Pide motivo y comentario, envía el reporte y después ofrece bloquear.</summary>
    public AsyncRelayCommand<FriendEntry> ReportCommand { get; }
    /// <summary>Abre «Cuenta» en «Entrar» (<see langword="true"/>) o en «Crear cuenta».</summary>
    public AsyncRelayCommand<bool> OpenAccountCommand { get; }
    /// <summary>Abre el perfil de una amistad (vitrina y logros compartidos); las solicitudes no tienen perfil.</summary>
    public AsyncRelayCommand<FriendEntry> OpenProfileCommand { get; }

    // ===================== Ciclo de vida =====================

    /// <summary>
    /// Al aparecer la página: empieza a escuchar los cambios de cuenta y carga (caché primero, luego servidor). Si la
    /// cuenta cambió mientras la página no estaba visible, borra antes lo mostrado. Si hay una operación en curso, la
    /// carga se hace al acabar esta.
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
        return RunAsync(token => LoadAsync(cacheFirst: true, token), LoadingDescription);
    }

    /// <summary>Al salir de la página: deja de escuchar la cuenta y cancela la operación en curso (no se aplica).</summary>
    public void Suspend()
    {
        _isVisible = false;
        _reloadWhenIdle = false;
        _account.AccountChanged -= OnAccountChanged;
        _operationCts?.Cancel();
        InvitationNotice = null;
        FriendCodeNotice = null;
    }

    /// <summary>Espera a que termine la recarga lanzada por el último cambio de cuenta (para tests).</summary>
    internal Task WhenAccountChangeHandledAsync() => _accountChangeTask;

    /// <summary>Puede llegar desde cualquier hilo: se pasa al contexto de la UI capturado en <see cref="InitializeAsync"/>.</summary>
    private void OnAccountChanged(object? sender, EventArgs e)
    {
        var context = _uiContext;
        if (context is null || SynchronizationContext.Current == context) HandleAccountChanged();
        else context.Post(static state => ((FriendsViewModel)state!).HandleAccountChanged(), this);
    }

    private void HandleAccountChanged()
    {
        if (!_isVisible) return;
        // Si ya se pide entrar (p. ej. una respuesta «sesión caducada» llegó antes que el evento), se conserva el motivo.
        var signedOutMessage = RequiresSignIn ? SignInMessage : SignedOutMessage;
        ResetForAccountChange();
        _operationCts?.Cancel();
        if (_account.CurrentAccountId is null)
        {
            // Sesión cerrada o caducada: no hay nada que recargar.
            _reloadWhenIdle = false;
            ShowSignInRequired(signedOutMessage);
            return;
        }
        if (IsBusy)
        {
            _reloadWhenIdle = true;
            return;
        }
        _accountChangeTask = RunAsync(token => LoadAsync(cacheFirst: true, token), LoadingDescription);
    }

    // ===================== Carga =====================

    /// <summary>
    /// Ejecuta una operación con su propio <see cref="CancellationTokenSource"/>, que cancelan <see cref="Suspend"/> y los
    /// cambios de cuenta. Nunca lanza. Si mientras tanto se pidió una recarga y la página sigue visible, la hace al final.
    /// Con <paramref name="confirm"/>, la confirmación se pide ya ocupado (sin indicador de carga): ninguna otra operación
    /// puede empezar mientras el diálogo está abierto, así que lo confirmado nunca se pierde en silencio. Si la página
    /// desaparece o cambia la cuenta durante el diálogo, la operación se descarta.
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
            // Sin «return» aquí: una recarga pedida durante el diálogo debe hacerse igualmente al final.
            if (confirmed && !cts.IsCancellationRequested) await operation(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Operación de amigos cancelada.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inesperado en la pantalla de amigos.");
            if (!cts.IsCancellationRequested) ErrorMessage = UnexpectedErrorMessage;
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            cts.Dispose();
            SetBusy(false);
        }

        if (_reloadWhenIdle && _isVisible)
        {
            _reloadWhenIdle = false;
            await RunAsync(token => LoadAsync(cacheFirst: true, token), LoadingDescription);
        }
    }

    /// <summary>
    /// Lista y código en paralelo. Con <paramref name="cacheFirst"/>, la caché del servicio se muestra en cuanto llega y
    /// después se refresca desde el servidor; sin él, se pide directamente al servidor.
    /// </summary>
    private async Task LoadAsync(bool cacheFirst, CancellationToken token)
    {
        var generation = _generation;
        ErrorMessage = null;
        // Los avisos de la tarjeta del código son de la carga u operación anterior; los del campo «Añadir» se quedan
        // porque hablan del código escrito, que sigue en el campo.
        ClearInvitationMessages();
        var summaryTask = GetSummaryShowingCacheAsync(cacheFirst, generation, token);
        var invitationTask = _friends.GetInvitationAsync(token);
        await Task.WhenAll(summaryTask, invitationTask);
        var summary = await summaryTask;
        var invitation = await invitationTask;
        if (IsStale(generation, token))
        {
            KeepSessionExpiredReason(summary);
            KeepSessionExpiredReason(invitation);
            return;
        }

        if (HandleAccountFailure(summary) || HandleAccountFailure(invitation)) return;
        // Después de las llamadas: si el almacén de sesión no se había leído, la cuenta solo se conoce ahora. Sin cambio
        // de generación, es la cuenta con la que se han hecho (si no, el servicio habría devuelto AccountChanged).
        _shownAccountId = _account.CurrentAccountId;
        MarkAttempted();

        if (summary.IsSuccess)
        {
            ApplySummary(summary.Value!);
            StaleNotice = null;
        }
        else
        {
            if (summary.Value is { } cached) ApplySummary(cached);
            StaleNotice = _summary is { } shown ? BuildStaleNotice(shown.RetrievedAtUtc) : null;
            ErrorMessage = DescribeFailure(summary);
        }

        if (invitation.IsSuccess)
        {
            Invitation = invitation.Value;
        }
        else
        {
            if (invitation.Value is { } last) Invitation = last;
            // El mismo fallo que la lista ya se cuenta arriba; uno distinto, en la tarjeta del código.
            if (summary.IsSuccess || summary.Status != invitation.Status) InvitationError = DescribeFailure(invitation);
        }

        if (HasError) _announcer.Announce(ErrorMessage!);
    }

    /// <summary>Resumen del servicio; si viene de la caché y se pidió así, lo muestra y lo refresca desde el servidor.</summary>
    private async Task<FriendsResult<FriendsSummary>> GetSummaryShowingCacheAsync(bool cacheFirst, int generation, CancellationToken token)
    {
        var result = await _friends.GetSummaryAsync(forceRefresh: !cacheFirst, token);
        if (!cacheFirst || !result.IsSuccess || result.Value is not { IsFromCache: true } cached || IsStale(generation, token))
            return result;
        MarkAttempted();
        ApplySummary(cached);
        return await _friends.GetSummaryAsync(forceRefresh: true, token);
    }

    /// <summary>Tras un cambio confirmado, la caché del servicio ya tiene el estado nuevo; con <paramref name="force"/>, el servidor.</summary>
    private async Task ReloadSummaryAsync(bool force, int generation, CancellationToken token)
    {
        var result = await _friends.GetSummaryAsync(force, token);
        if (IsDiscarded(generation, token, result)) return;
        if (result.Value is { } summary) ApplySummary(summary);
        if (result.IsSuccess) { if (force) StaleNotice = null; }
        else if (_summary is { } shown) StaleNotice = BuildStaleNotice(shown.RetrievedAtUtc);
    }

    private void ApplySummary(FriendsSummary summary)
    {
        _summary = summary;
        // La solicitud del aviso ya no está enviada: la otra persona la aceptó o la rechazó, se canceló en otro dispositivo
        // o las dos solicitudes cruzadas se convirtieron en amistad. Desde el envío solo se aplican respuestas posteriores
        // a él (una operación a la vez), así que una lista sin ella significa que ya no existe.
        if (_friendCodeNoticeRequestId is { } noticeId &&
            (summary.Outgoing.All(r => r.Id != noticeId) ||
             (_friendCodeNoticeAccountId is { } noticeAccount && summary.Friends.Any(f => f.AccountId == noticeAccount))))
            FriendCodeNotice = null;
        var zone = _time.LocalTimeZone;
        var groups = new List<FriendGroup>(3);
        if (summary.Incoming.Count > 0)
            groups.Add(new FriendGroup(FriendEntryKind.Incoming, summary.Incoming.Select(r => FriendEntry.Incoming(r, zone))));
        if (summary.Outgoing.Count > 0)
            groups.Add(new FriendGroup(FriendEntryKind.Outgoing, summary.Outgoing.Select(r => FriendEntry.Outgoing(r, zone))));
        if (summary.Friends.Count > 0)
            groups.Add(new FriendGroup(FriendEntryKind.Friend, summary.Friends.Select(f => FriendEntry.Friend(f, zone))));
        ReplaceGroups(groups);
        NotifyEmptyChanged();
        NotifyListFooter();
    }

    private void NotifyListFooter()
    {
        OnPropertyChanged(nameof(ShowNoFriendsYet));
        OnPropertyChanged(nameof(ShowInvitationHero));
        var note = ShowNoFriendsYet ? NoFriendsYetNote : null;
        if (ListFooter.Note != note) ListFooter = note is null ? FriendsListFooter.Empty : new FriendsListFooter(note);
    }

    /// <summary>
    /// Con los mismos grupos en el mismo orden, sustituye solo los que cambian (un Reset de la colección hace saltar la
    /// lista al principio; la caché y el servidor suelen coincidir y entonces no se toca nada). Si cambia la estructura,
    /// la reconstruye.
    /// </summary>
    private void ReplaceGroups(List<FriendGroup> groups)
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

    // ===================== Código de invitación =====================

    private async Task CreateInvitationAsync()
    {
        if (IsBusy || !ShowContent) return;
        var generation = _generation;
        ClearInvitationMessages();
        var regenerate = IsInvitationActive;
        await RunAsync(async token =>
        {
            var result = await _friends.CreateInvitationAsync(token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess)
            {
                Invitation = result.Value;
                SetInvitationNotice(regenerate ? RegeneratedNotice : CreatedNotice);
            }
            else SetInvitationError(DescribeFailure(result));
        }, CreatingCodeDescription,
        regenerate ? () => _dialogs.ConfirmAsync(RegenerateTitle, RegenerateMessage, RegenerateAccept) : null);
    }

    private async Task RevokeInvitationAsync()
    {
        if (IsBusy || !ShowContent || !IsInvitationActive) return;
        var generation = _generation;
        ClearInvitationMessages();
        await RunAsync(async token =>
        {
            var result = await _friends.RevokeInvitationAsync(token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess)
            {
                Invitation = InvitationState.Inactive;
                SetInvitationNotice(RevokedNotice);
            }
            else SetInvitationError(DescribeFailure(result));
        }, RevokingCodeDescription,
        () => _dialogs.ConfirmAsync(RevokeTitle, RevokeMessage, RevokeAccept));
    }

    /// <summary>Copia el código con guion («ABCD-EFGH»): al canjearlo, el servicio quita el guion.</summary>
    private async Task CopyCodeAsync()
    {
        if (!HasInvitationCode) return;
        ClearInvitationMessages();
        try
        {
            await _clipboard.SetTextAsync(InvitationCode);
            SetInvitationNotice(CopiedNotice);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo copiar el código de invitación.");
            SetInvitationError(CopyFailedMessage);
        }
    }

    /// <summary>Hoja de compartir nativa. Cerrarla sin compartir no es un error.</summary>
    private async Task ShareCodeAsync()
    {
        if (!HasInvitationCode) return;
        ClearInvitationMessages();
        try
        {
            await _share.RequestAsync(new ShareTextRequest { Title = ShareTitle, Text = BuildShareText() });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo abrir el menú de compartir.");
            SetInvitationError(ShareFailedMessage);
        }
    }

    /// <summary>«Añádeme como amigo en StudyFlow con mi código ABCD-EFGH. Vale hasta el 22 de noviembre a las 18:30.»</summary>
    internal string BuildShareText()
    {
        var text = string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ShareText, InvitationCode);
        return Invitation?.ExpiresAtUtc is { } expires
            ? string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ShareTextValidUntil, text,
                FormatLocal(expires, AppResources.Friends_ShareValidUntilFormat))
            : text;
    }

    // ===================== Añadir amigo =====================

    private async Task SendRequestAsync()
    {
        if (IsBusy || !ShowContent) return;
        FriendCodeError = null;
        FriendCodeNotice = null;
        ErrorMessage = null;
        // La misma validación que el servicio, para marcar el campo sin llamar al servidor.
        var localError = FriendRules.ValidateInvitationCode(FriendRules.NormalizeInvitationCode(FriendCode));
        if (localError is not null)
        {
            SetFriendCodeError(localError);
            return;
        }
        var generation = _generation;
        await RunAsync(async token =>
        {
            var result = await _friends.SendFriendRequestAsync(FriendCode, token);
            if (IsDiscarded(generation, token, result)) return;
            switch (result.Status)
            {
                case FriendsResultStatus.Success:
                    FriendCode = string.Empty;
                    var name = FriendEntry.NameOrDefault(result.Value?.DisplayName);
                    FriendCodeNotice = string.Format(CultureInfo.CurrentCulture, AppResources.Friends_RequestSentNotice, name);
                    _friendCodeNoticeRequestId = result.Value?.Id;
                    _friendCodeNoticeAccountId = result.Value?.AccountId;
                    _announcer.Announce(FriendCodeNotice);
                    await ReloadSummaryAsync(force: false, generation, token);
                    break;
                case FriendsResultStatus.ValidationFailed:
                    SetFriendCodeError(FirstFieldError(result, FriendFields.Code) ?? CheckCodeMessage);
                    break;
                case FriendsResultStatus.InvitationInvalid:
                case FriendsResultStatus.OwnInvitation:
                case FriendsResultStatus.FriendLimitReached:
                case FriendsResultStatus.RequestLimitReached:
                case FriendsResultStatus.BlockedByAccount:
                case FriendsResultStatus.AccountBlocked:
                case FriendsResultStatus.RequestsClosed:
                    SetFriendCodeError(DescribeFailure(result));
                    break;
                case FriendsResultStatus.AlreadyFriends:
                case FriendsResultStatus.RequestAlreadyPending:
                    // La lista mostrada puede no tenerla todavía: se trae del servidor.
                    SetFriendCodeError(DescribeFailure(result));
                    await ReloadSummaryAsync(force: true, generation, token);
                    break;
                default:
                    ErrorMessage = DescribeFailure(result);
                    _announcer.Announce(ErrorMessage);
                    break;
            }
        }, SendingDescription);
    }

    // ===================== Solicitudes y amigos =====================

    private Task AcceptAsync(FriendEntry? entry) =>
        RunEntryOperationAsync(entry, FriendEntryKind.Incoming, AcceptFailedTitle,
            async token => await _friends.AcceptFriendRequestAsync(entry!.Id, token),
            e => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_AcceptedAnnouncement, e.DisplayName));

    private Task RejectAsync(FriendEntry? entry) =>
        RunEntryOperationAsync(entry, FriendEntryKind.Incoming, RejectFailedTitle,
            token => _friends.RejectFriendRequestAsync(entry!.Id, token),
            e => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_RejectedAnnouncement, e.DisplayName));

    private Task CancelRequestAsync(FriendEntry? entry) =>
        RunEntryOperationAsync(entry, FriendEntryKind.Outgoing, CancelFailedTitle,
            token => _friends.CancelFriendRequestAsync(entry!.Id, token),
            e => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_CanceledAnnouncement, e.DisplayName),
            onGone: ClearSentNoticeFor);

    /// <summary>
    /// La solicitud cancelada (o que ya no existe) es la del aviso «Solicitud enviada a…»: el aviso deja de ser cierto.
    /// Sin identificador conocido, cualquier solicitud enviada que desaparece lo borra.
    /// </summary>
    private void ClearSentNoticeFor(FriendEntry entry)
    {
        if (!HasFriendCodeNotice) return;
        if (_friendCodeNoticeRequestId is { } id && id != entry.Id) return;
        FriendCodeNotice = null;
    }

    private async Task RemoveFriendAsync(FriendEntry? entry)
    {
        if (entry is not { Kind: FriendEntryKind.Friend }) return;
        await RunEntryOperationAsync(entry, FriendEntryKind.Friend, RemoveFailedTitle,
            token => _friends.RemoveFriendAsync(entry.Id, token),
            e => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_RemovedAnnouncement, e.DisplayName),
            () => _dialogs.ConfirmAsync(RemoveTitle, BuildRemoveMessage(entry), RemoveAccept));
    }

    /// <summary>«Dejaréis de ser amigos. Para volver a serlo, uno de los dos tendrá que enviar otra solicitud.»</summary>
    internal static string BuildRemoveMessage(FriendEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Friends_RemoveMessage, entry.DisplayName);

    // ===================== Bloquear y reportar =====================

    /// <summary>Motivos de reporte en el orden en que se ofrecen.</summary>
    public static IReadOnlyList<ReportReason> ReportReasonOrder { get; } =
        Array.AsReadOnly(new[]
        {
            ReportReason.Spam, ReportReason.Harassment, ReportReason.InappropriateName, ReportReason.Impersonation, ReportReason.Other
        });

    /// <summary>Texto de cada motivo en la hoja de motivos.</summary>
    public static string ReportReasonLabel(ReportReason reason) => reason switch
    {
        ReportReason.Spam => AppResources.Friends_ReasonSpam,
        ReportReason.Harassment => AppResources.Friends_ReasonHarassment,
        ReportReason.InappropriateName => AppResources.Friends_ReasonInappropriateName,
        ReportReason.Impersonation => AppResources.Friends_ReasonImpersonation,
        ReportReason.Other => AppResources.Friends_ReasonOther,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Motivo de reporte desconocido.")
    };

    public static string ViewProfileAction => AppResources.Friends_ViewProfile;
    public static string RemoveFriendAction => AppResources.Friends_RemoveFriendAction;

    /// <summary>
    /// Hoja «Más…» de una fila. En un amigo: «Ver perfil», «Eliminar amistad» y «Reportar»; en una solicitud, solo
    /// «Reportar». «Bloquear» va siempre como opción destructiva (eliminar la amistad también pide confirmación). Sin
    /// conexión solo queda «Ver perfil» (el perfil tiene copia en caché); en una solicitud el botón está deshabilitado.
    /// Si la cuenta cambia o la página desaparece con la hoja abierta, la elección se descarta.
    /// </summary>
    private async Task ShowMoreActionsAsync(FriendEntry? entry)
    {
        if (entry is null || IsBusy || !ShowContent) return;
        var online = CanUseNetwork;
        if (!online && !entry.IsFriend) return;
        var generation = _generation;
        string[] options = !online ? [ViewProfileAction]
            : entry.IsFriend ? [ViewProfileAction, RemoveFriendAction, ReportAction] : [ReportAction];
        var choice = await _dialogs.ChooseAsync(entry.DisplayName, CancelText, online ? BlockAction : null, options);
        if (generation != _generation || !_isVisible) return;
        if (choice == BlockAction) await BlockAsync(entry);
        else if (choice == ReportAction) await ReportAsync(entry);
        else if (choice == RemoveFriendAction) await RemoveFriendAsync(entry);
        else if (choice == ViewProfileAction) await OpenProfileCommand.ExecuteAsync(entry);
    }

    private async Task BlockAsync(FriendEntry? entry)
    {
        if (entry is null || !CanUseNetwork) return;
        var generation = _generation;
        ErrorMessage = null;
        await RunAsync(token => BlockEntryAsync(entry, generation, token), BlockingDescription,
            () => _dialogs.ConfirmAsync(BlockTitle, BuildBlockMessage(entry), BlockAccept));
    }

    /// <summary>Bloquea (ya confirmado). La caché del servicio ya quita la amistad y las solicitudes de esa cuenta.</summary>
    private async Task BlockEntryAsync(FriendEntry entry, int generation, CancellationToken token)
    {
        var result = await _friends.BlockAsync(entry.AccountId, token);
        if (IsDiscarded(generation, token, result)) return;
        if (result.IsSuccess)
        {
            _announcer.Announce(BuildBlockedAnnouncement(entry));
            await ReloadSummaryAsync(force: false, generation, token);
            return;
        }
        if (result.Status == FriendsResultStatus.AccountNotFound)
        {
            // Ya no había relación: la lista mostrada estaba desfasada.
            await ReloadSummaryAsync(force: true, generation, token);
            if (IsStale(generation, token)) return;
        }
        await _dialogs.ShowAlertAsync(BlockFailedTitle, DescribeFailure(result));
    }

    /// <summary>
    /// Motivo y comentario (en la fase de confirmación, sin indicador de carga), envío y, si sale bien, oferta de bloquear.
    /// </summary>
    private async Task ReportAsync(FriendEntry? entry)
    {
        if (entry is null || !CanUseNetwork) return;
        var generation = _generation;
        ErrorMessage = null;
        var reason = ReportReason.Other;
        string? comment = null;
        await RunAsync(async token =>
        {
            var result = await _friends.ReportAsync(entry.AccountId, reason, comment, token);
            if (IsDiscarded(generation, token, result)) return;
            switch (result.Status)
            {
                case FriendsResultStatus.Success:
                    _announcer.Announce(ReportSentTitle);
                    await OfferBlockAfterReportAsync(entry, generation, token);
                    break;
                case FriendsResultStatus.ValidationFailed:
                    await _dialogs.ShowAlertAsync(ReportFailedTitle, FirstFieldError(result, FriendFields.Comment) ?? CheckDataMessage);
                    break;
                case FriendsResultStatus.AccountNotFound:
                    await ReloadSummaryAsync(force: true, generation, token);
                    if (IsStale(generation, token)) return;
                    await _dialogs.ShowAlertAsync(ReportFailedTitle, DescribeFailure(result));
                    break;
                default:
                    await _dialogs.ShowAlertAsync(ReportFailedTitle, DescribeFailure(result));
                    break;
            }
        }, ReportingDescription, async () =>
        {
            if (await AskReportDetailsAsync(entry) is not { } details) return false;
            (reason, comment) = details;
            return true;
        });
    }

    /// <summary>
    /// Hoja de motivos y, después, el comentario (obligatorio con «Otro motivo»). Un comentario no válido vuelve a
    /// pedirse con el error y lo escrito. Null si se cancela en cualquier paso.
    /// </summary>
    private async Task<(ReportReason Reason, string? Comment)?> AskReportDetailsAsync(FriendEntry entry)
    {
        var labels = ReportReasonOrder.Select(ReportReasonLabel).ToArray();
        var choice = await _dialogs.ChooseAsync(BuildReportReasonTitle(entry), CancelText, null, labels);
        var index = Array.IndexOf(labels, choice);
        if (index < 0) return null;
        var reason = ReportReasonOrder[index];

        var draft = string.Empty;
        string? error = null;
        while (true)
        {
            var message = error is null ? BuildReportCommentMessage(reason) : BuildReportCommentRetryMessage(error);
            var text = await _dialogs.PromptAsync(ReportCommentTitle, message, draft, ReportSendAccept, CancelText,
                Keyboard.Text, ReportRules.CommentMaxLength);
            if (text is null) return null;
            var normalized = ReportRules.NormalizeComment(text);
            error = ReportRules.ValidateComment(reason, normalized);
            if (error is null) return (reason, normalized);
            draft = text;
        }
    }

    /// <summary>Tras un reporte correcto: «¿Bloquear también?». Aceptar bloquea sin otra confirmación (el texto explica el efecto).</summary>
    private async Task OfferBlockAfterReportAsync(FriendEntry entry, int generation, CancellationToken token)
    {
        SetBusy(true, awaitingConfirmation: true);
        var block = await _dialogs.ConfirmAsync(ReportSentTitle, BuildOfferBlockMessage(entry), BlockAccept, NotNowText);
        SetBusy(true);
        if (!block || IsStale(generation, token)) return;
        BusyDescription = BlockingDescription;
        await BlockEntryAsync(entry, generation, token);
    }

    /// <summary>Efecto de bloquear, para la confirmación.</summary>
    internal static string BuildBlockMessage(FriendEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Friends_BlockMessage, entry.DisplayName);

    internal static string BuildBlockedAnnouncement(FriendEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Friends_BlockedAnnouncement, entry.DisplayName);

    internal static string BuildReportReasonTitle(FriendEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ReportReasonTitle, entry.DisplayName);

    internal static string BuildReportCommentMessage(ReportReason reason) => reason == ReportReason.Other
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ReportCommentRequired, ReportRules.CommentMaxLength, ReportPrivacyNote)
        : string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ReportCommentOptional, ReportRules.CommentMaxLength, ReportPrivacyNote);

    /// <summary>
    /// Al repetir el comentario: el error y la nota de privacidad, sin volver a pegar la instrucción inicial (con «Otro
    /// motivo» el error ya es la instrucción: «Cuenta brevemente el motivo del reporte.»).
    /// </summary>
    internal static string BuildReportCommentRetryMessage(string error) => $"{error} {ReportPrivacyNote}";

    internal static string ReportPrivacyNote => AppResources.Friends_ReportPrivacyNote;

    internal static string BuildOfferBlockMessage(FriendEntry entry) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Friends_OfferBlockMessage, entry.DisplayName, BuildBlockMessage(entry));

    /// <summary>
    /// Aceptar, rechazar, cancelar o eliminar: los fallos van en una alerta (la fila puede estar lejos de la cabecera);
    /// si la solicitud ya no existe, se avisa y se trae la lista del servidor.
    /// </summary>
    private async Task RunEntryOperationAsync(FriendEntry? entry, FriendEntryKind kind, string failureTitle,
        Func<CancellationToken, Task<FriendsResult>> call, Func<FriendEntry, string> successAnnouncement,
        Func<Task<bool>>? confirm = null, Action<FriendEntry>? onGone = null)
    {
        if (entry is null || entry.Kind != kind || !CanUseNetwork) return;
        var generation = _generation;
        ErrorMessage = null;
        await RunAsync(async token =>
        {
            var result = await call(token);
            if (IsDiscarded(generation, token, result)) return;
            if (result.IsSuccess)
            {
                onGone?.Invoke(entry);
                _announcer.Announce(successAnnouncement(entry));
                await ReloadSummaryAsync(force: false, generation, token);
            }
            else if (result.Status == FriendsResultStatus.RequestNotFound)
            {
                onGone?.Invoke(entry);
                await ReloadSummaryAsync(force: true, generation, token);
                if (IsStale(generation, token)) return;
                await _dialogs.ShowAlertAsync(RequestGoneTitle, RequestNotFoundMessage);
            }
            else await _dialogs.ShowAlertAsync(failureTitle, DescribeFailure(result));
        }, UpdatingDescription, confirm);
    }

    // ===================== Estados y mensajes =====================

    /// <summary>
    /// Sin sesión o sesión caducada: se borran los datos y se pide entrar. La cuenta cambió durante la llamada: se
    /// descarta en silencio y se recarga al acabar. Devuelve true si el resultado ya está gestionado.
    /// </summary>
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

    /// <summary>Mensaje en español, sin detalles técnicos, para cada resultado fallido.</summary>
    internal static string DescribeFailure(FriendsResult result) => result.Status switch
    {
        FriendsResultStatus.ValidationFailed => CheckDataMessage,
        FriendsResultStatus.NotSignedIn => NotSignedInMessage,
        FriendsResultStatus.SessionExpired => SessionExpiredMessage,
        FriendsResultStatus.StorageFailed => StorageFailedMessage,
        FriendsResultStatus.AccountChanged => AccountChangedMessage,
        FriendsResultStatus.NoNetwork => NoNetworkMessage,
        FriendsResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        FriendsResultStatus.ServerUnavailable => ServerUnavailableMessage,
        FriendsResultStatus.TooManyRequests => AccountViewModel.DescribeTooManyRequests(result.RetryAfter),
        FriendsResultStatus.InvitationInvalid => InvitationInvalidMessage,
        FriendsResultStatus.OwnInvitation => OwnInvitationMessage,
        FriendsResultStatus.AlreadyFriends => AlreadyFriendsMessage,
        FriendsResultStatus.RequestAlreadyPending => RequestAlreadyPendingMessage,
        FriendsResultStatus.FriendLimitReached => FriendLimitReachedMessage,
        FriendsResultStatus.RequestLimitReached => RequestLimitReachedMessage,
        FriendsResultStatus.RequestNotFound => RequestNotFoundMessage,
        FriendsResultStatus.BlockedByAccount => BlockedByAccountMessage,
        FriendsResultStatus.AccountBlocked => AccountBlockedMessage,
        FriendsResultStatus.RequestsClosed => RequestsClosedMessage,
        FriendsResultStatus.AccountNotFound => AccountNotFoundMessage,
        FriendsResultStatus.BlockLimitReached => BlockLimitReachedMessage,
        FriendsResultStatus.ReportLimitReached => ReportLimitReachedMessage,
        _ => UnexpectedErrorMessage
    };

    private static string? FirstFieldError(FriendsResult result, string field) =>
        result.FieldErrors.FirstOrDefault(e => string.Equals(e.Key, field, StringComparison.OrdinalIgnoreCase))
            .Value?.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));

    /// <summary>«Mostrando los datos de las 18:30; pueden no estar actualizados.» (con la fecha si no es de hoy).</summary>
    internal string BuildStaleNotice(DateTimeOffset retrievedAtUtc) => SharingMessages.BuildStaleNotice(retrievedAtUtc, _time);

    private string FormatLocal(DateTimeOffset utc, string format) =>
        TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone).ToString(format, CultureInfo.CurrentCulture);

    private bool IsStale(int generation, CancellationToken token) =>
        token.IsCancellationRequested || generation != _generation;

    /// <summary>Respuesta descartada (de otra generación o cancelada) o ya gestionada como fallo de cuenta.</summary>
    private bool IsDiscarded(int generation, CancellationToken token, FriendsResult result)
    {
        if (!IsStale(generation, token)) return HandleAccountFailure(result);
        KeepSessionExpiredReason(result);
        return true;
    }

    /// <summary>
    /// Respuesta descartada porque el cierre de sesión llegó antes como cambio de cuenta: si dice que la sesión caducó y
    /// ya se pide entrar sin cuenta, se cambia solo el mensaje («caducada» en vez de «cerrada»); no se aplica ningún dato.
    /// </summary>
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
        _summary = null;
        Groups.Clear();
        Invitation = null;
        FriendCode = string.Empty;
        FriendCodeError = null;
        FriendCodeNotice = null;
        ClearInvitationMessages();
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

    private void ClearInvitationMessages()
    {
        InvitationError = null;
        InvitationNotice = null;
    }

    private void SetInvitationNotice(string message)
    {
        InvitationNotice = message;
        _announcer.Announce(message);
    }

    private void SetInvitationError(string message)
    {
        InvitationError = message;
        _announcer.Announce(message);
    }

    private void SetFriendCodeError(string message)
    {
        FriendCodeError = message;
        _announcer.Announce(message);
    }

    private void SetBusy(bool busy, bool awaitingConfirmation = false)
    {
        _awaitingConfirmation = busy && awaitingConfirmation;
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(ShowBusyIndicator));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanUseNetwork));
        RefreshCommand.NotifyCanExecuteChanged();
        CreateInvitationCommand.NotifyCanExecuteChanged();
        RevokeInvitationCommand.NotifyCanExecuteChanged();
        CopyCodeCommand.NotifyCanExecuteChanged();
        ShareCodeCommand.NotifyCanExecuteChanged();
        SendRequestCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowContent));
        NotifyListFooter();
        NotifyEmptyChanged();
        NotifyInvitation();
    }

    private void NotifyInvitation()
    {
        OnPropertyChanged(nameof(IsInvitationActive));
        OnPropertyChanged(nameof(HasInvitationCode));
        OnPropertyChanged(nameof(ShowActiveWithoutCode));
        OnPropertyChanged(nameof(ShowNoInvitation));
        OnPropertyChanged(nameof(ShowInvitationUnknown));
        OnPropertyChanged(nameof(InvitationCode));
        OnPropertyChanged(nameof(InvitationCodeDescription));
        OnPropertyChanged(nameof(InvitationExpiry));
        NotifyCommands();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la pantalla de amigos.");
        ErrorMessage = UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OpenProfileAsync(FriendEntry? entry)
    {
        if (entry is not { Kind: FriendEntryKind.Friend } || !ShowContent) return Task.CompletedTask;
        return _navigation.GoToAsync(FriendProfileViewModel.Route,
            FriendProfileViewModel.BuildParameters(entry.AccountId, entry.DisplayName));
    }

    private Task OnProfileNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir el perfil de una amistad.");
        ErrorMessage = ProfileNavigationFailedMessage;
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
        _logger.LogWarning(ex, "No se pudo abrir la pantalla de cuenta desde Amigos.");
        ErrorMessage = AppResources.Friends_AccountNavigationFailed;
        return Task.CompletedTask;
    }
}

/// <summary>Contenido del pie de la lista de Amigos: la nota «Aún no tienes amigos…» o nada (solo el margen).</summary>
public sealed record FriendsListFooter(string? Note)
{
    public static readonly FriendsListFooter Empty = new((string?)null);

    public bool HasNote => !string.IsNullOrEmpty(Note);
}

public enum FriendEntryKind
{
    Incoming,
    Outgoing,
    Friend
}

/// <summary>Fila de la lista de Amigos: una solicitud recibida, una enviada o un amigo.</summary>
public sealed class FriendEntry
{
    public static string UnnamedDisplayName => AppResources.Friends_UnnamedDisplayName;

    private FriendEntry(FriendEntryKind kind, Guid id, Guid accountId, string? displayName, string detail)
    {
        Kind = kind;
        Id = id;
        AccountId = accountId;
        DisplayName = NameOrDefault(displayName);
        Detail = detail;
    }

    public FriendEntryKind Kind { get; }
    /// <summary>Identificador de la solicitud o, en un amigo, el de su cuenta.</summary>
    public Guid Id { get; }
    /// <summary>Cuenta de la otra persona.</summary>
    public Guid AccountId { get; }
    public string DisplayName { get; }
    /// <summary>Semilla del color del avatar: el Id público de la cuenta, nunca el correo.</summary>
    public string AvatarSeed => AvatarView.SeedFor(AccountId);
    /// <summary>«Recibida el 3 de noviembre de 2026», «Enviada el…» o «Amigos desde el…».</summary>
    public string Detail { get; }
    public bool IsIncoming => Kind == FriendEntryKind.Incoming;
    public bool IsOutgoing => Kind == FriendEntryKind.Outgoing;
    public bool IsFriend => Kind == FriendEntryKind.Friend;
    /// <summary>Solicitud (recibida o enviada): sin perfil que abrir.</summary>
    public bool IsRequest => Kind != FriendEntryKind.Friend;
    /// <summary>Descripción única de la fila para lectores de pantalla.</summary>
    public string Description => $"{DisplayName}. {Detail}.";
    /// <summary>
    /// Descripción de la zona del nombre en las solicitudes. En un amigo la lleva el botón que abre su perfil (encima de
    /// esa zona, para el foco del teclado), así que la zona no se anuncia dos veces.
    /// </summary>
    public string HeaderDescription => IsFriend ? string.Empty : Description;
    public string AcceptDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_AcceptDescription, DisplayName);
    public string RejectDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_RejectDescription, DisplayName);
    public string CancelDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_CancelDescription, DisplayName);
    public string MoreDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_MoreDescription, DisplayName);
    /// <summary>Zona tocable del nombre de un amigo (abre su perfil), para lectores de pantalla.</summary>
    public string ProfileDescription => string.Format(CultureInfo.CurrentCulture, AppResources.Friends_ProfileDescription, DisplayName, Detail);

    public static FriendEntry Incoming(FriendRequestItem request, TimeZoneInfo zone) =>
        new(FriendEntryKind.Incoming, request.Id, request.AccountId, request.DisplayName,
            string.Format(CultureInfo.CurrentCulture, AppResources.Friends_EntryReceived, FormatDate(request.CreatedAtUtc, zone)));

    public static FriendEntry Outgoing(FriendRequestItem request, TimeZoneInfo zone) =>
        new(FriendEntryKind.Outgoing, request.Id, request.AccountId, request.DisplayName,
            string.Format(CultureInfo.CurrentCulture, AppResources.Friends_EntrySent, FormatDate(request.CreatedAtUtc, zone)));

    public static FriendEntry Friend(FriendItem friend, TimeZoneInfo zone) =>
        new(FriendEntryKind.Friend, friend.AccountId, friend.AccountId, friend.DisplayName,
            string.Format(CultureInfo.CurrentCulture, AppResources.Friends_EntryFriendsSince, FormatDate(friend.SinceUtc, zone)));

    internal bool HasSameContent(FriendEntry other) =>
        Kind == other.Kind && Id == other.Id && AccountId == other.AccountId &&
        DisplayName == other.DisplayName && Detail == other.Detail;

    internal static string NameOrDefault(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? UnnamedDisplayName : displayName.Trim();

    private static string FormatDate(DateTimeOffset utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(utc, zone).ToString(AppResources.Common_DateLongFormat, CultureInfo.CurrentCulture);
}

/// <summary>Grupo de la <c>CollectionView</c> agrupada de Amigos: recibidas, enviadas o amigos.</summary>
public sealed class FriendGroup(FriendEntryKind kind, IEnumerable<FriendEntry> entries) : List<FriendEntry>(entries)
{
    public FriendEntryKind Kind { get; } = kind;

    public string Title => Kind switch
    {
        FriendEntryKind.Incoming => AppResources.Friends_GroupIncoming,
        FriendEntryKind.Outgoing => AppResources.Friends_GroupOutgoing,
        _ => AppResources.Friends_Title
    };

    /// <summary>«1 solicitud · acepta o rechaza», «2 solicitudes · esperando respuesta», «3 amigos».</summary>
    public string Summary => Kind switch
    {
        FriendEntryKind.Incoming => Plural(Count, AppResources.Friends_IncomingSummary_One, AppResources.Friends_IncomingSummary_Other),
        FriendEntryKind.Outgoing => Plural(Count, AppResources.Friends_OutgoingSummary_One, AppResources.Friends_OutgoingSummary_Other),
        _ => Plural(Count, AppResources.Friends_FriendCount_One, AppResources.Friends_FriendCount_Other)
    };

    /// <summary>Lo mismo para lectores de pantalla, sin «·».</summary>
    public string Description => $"{Title}: {Summary.Replace(" · ", ", ", StringComparison.Ordinal)}";

    /// <summary>Mismas filas, en el mismo orden y con el mismo texto: no hace falta sustituir el grupo en la lista.</summary>
    internal bool HasSameEntries(FriendGroup other) =>
        Kind == other.Kind && Count == other.Count && this.Zip(other).All(pair => pair.First.HasSameContent(pair.Second));

    private static string Plural(int count, string one, string other) =>
        count == 1 ? one : string.Format(CultureInfo.CurrentCulture, other, count);
}
