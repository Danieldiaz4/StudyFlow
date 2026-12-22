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
/// ViewModel de <c>AccountPage</c> («Cuenta»): crear cuenta, entrar y cerrar sesión. La cuenta es opcional y la
/// pantalla no usa la red al abrirse: el estado sale de <see cref="IAccountService.GetCurrentAsync"/> (lectura local).
/// El historial y el alias local nunca se suben ni se borran; solo se envían email, contraseña y nombre visible.
/// Una operación a la vez (<see cref="BaseViewModel.IsBusy"/>); si la página desaparece, se cancela, su resultado no se
/// aplica y, al terminar, se vuelve a leer el estado real de la cuenta.
/// </summary>
public sealed class AccountViewModel : BaseViewModel, IQueryAttributable
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Cuenta» de Mi perfil).</summary>
    public const string Route = "cuenta";
    /// <summary>Parámetro de vuelta desde «Recuperar la contraseña»: email con el que entrar.</summary>
    public const string EmailParameter = "email";
    /// <summary>Parámetro de vuelta desde «Recuperar la contraseña»: la contraseña se cambió (bool).</summary>
    public const string PasswordChangedParameter = "passwordChanged";
    /// <summary>Parámetro de apertura: mostrar «Entrar» en lugar de «Crear cuenta» (bool).</summary>
    public const string SignInParameter = "signIn";

    public static string PasswordChangedNotice => AppResources.Account_PasswordChangedNotice;
    public static string EmailConfirmedNotice => AppResources.Account_EmailConfirmedNotice;
    public static string EmailAlreadyConfirmedNotice => AppResources.Account_EmailAlreadyConfirmedNotice;
    public static string OpenPasswordResetFailedMessage => AppResources.Account_OpenPasswordResetFailed;
    public static string RegisterPasswordHelp =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Account_RegisterPasswordHelp, AccountRules.PasswordMinLength);

    public static string LoadErrorMessage => AppResources.Account_LoadError;
    public static string UnexpectedErrorMessage => AppResources.Common_UnexpectedError;
    public static string CheckFieldsMessage => AppResources.Account_CheckFields;
    public static string CheckDataMessage => AppResources.Common_CheckData;
    public static string EmailTakenMessage => AppResources.Account_EmailTaken;
    public static string InvalidCredentialsMessage => AppResources.Account_InvalidCredentials;
    public static string LockedOutMessage => AppResources.Account_LockedOut;
    public static string NoNetworkMessage => AppResources.Account_NoNetwork;
    public static string ServerNotConfiguredMessage => AppResources.Account_ServerNotConfigured;
    public static string ServerUnavailableMessage => AppResources.Common_ServerUnavailable;
    public static string TooManyRequestsMessage => AppResources.Account_TooManyRequests;
    public static string StorageFailedMessage => AppResources.Account_StorageFailed;
    public static string SessionExpiredMessage => AppResources.Account_SessionExpired;
    public static string SwitchExpiredMessage => AppResources.Account_SwitchExpired;
    public static string NotSignedInMessage => AppResources.Account_NotSignedIn;
    public static string SwitchCancelledMessage => AppResources.Account_SwitchCancelled;
    public static string PasswordRequiredMessage => AppResources.Account_PasswordRequired;
    public static string OpenPrivacyFailedMessage => AppResources.Account_OpenPrivacyFailed;

    public static string RegisterSwitchTitle => AppResources.Account_RegisterSwitchTitle;
    public static string RegisterSwitchMessage => AppResources.Account_RegisterSwitchMessage;
    public static string RegisterSwitchAccept => AppResources.Account_Register;
    public static string LoginSwitchTitle => AppResources.Account_LoginSwitchTitle;
    public static string LoginSwitchAccept => AppResources.Account_SignIn;
    public static string LogoutTitle => AppResources.Account_LogoutTitle;
    public static string LogoutMessage => AppResources.Account_LogoutMessage;
    public static string LogoutAccept => AppResources.Account_Logout;
    public static string LoggedOutAnnouncement => AppResources.Account_LoggedOutAnnouncement;

    public static string CheckingDescription => AppResources.Account_CheckingDescription;
    public static string SigningInDescription => AppResources.Account_SigningInDescription;
    public static string RegisteringDescription => AppResources.Account_RegisteringDescription;
    public static string SigningOutDescription => AppResources.Account_SigningOutDescription;
    public static string SendingCodeDescription => AppResources.Account_SendingCodeDescription;
    public static string ConfirmingEmailDescription => AppResources.Account_ConfirmingEmailDescription;

    private readonly IAccountService _accounts;
    private readonly DBManager _db;
    private readonly IDialogService _dialogs;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly INavigationService _navigation;
    private readonly ILogger<AccountViewModel> _logger;
    private CancellationTokenSource? _operationCts;
    private AccountInfo? _account;
    private bool _loaded;
    private bool _loadFailed;
    private bool _displayNamePrefilled;
    private bool _reloadWhenIdle;
    private string _busyDescription = CheckingDescription;
    private bool _isRegisterMode = true;
    private string _email = string.Empty;
    private string _password = string.Empty;
    private string _displayName = string.Empty;
    private string? _emailError;
    private string? _passwordError;
    private string? _displayNameError;
    private string? _notice;
    /// <summary>Último aviso de contraseña cambiada aplicado: una repetición del mismo parámetro no lo vuelve a mostrar.</summary>
    private PasswordChangedToken? _appliedPasswordChange;

    /// <param name="time">Reloj de la espera entre envíos de códigos; por defecto, el del sistema.</param>
    /// <param name="resendTimes">Esperas recordadas entre visitas a la página (Singleton); sin él, solo en esta instancia.</param>
    public AccountViewModel(IAccountService accounts, DBManager db, IDialogService dialogs, IAccessibilityAnnouncer announcer,
        INavigationService navigation, ILogger<AccountViewModel> logger, TimeProvider? time = null,
        CodeResendRegistry? resendTimes = null)
    {
        _accounts = accounts;
        _db = db;
        _dialogs = dialogs;
        _announcer = announcer;
        _navigation = navigation;
        _logger = logger;
        OpenPrivacyCommand = new AsyncRelayCommand(() => _navigation.GoToAsync(PrivacyViewModel.Route), OnNavigationErrorAsync,
            () => !IsBusy && IsSignedIn);
        ShowLoginCommand = new RelayCommand(() => SetMode(register: false), () => !IsBusy);
        ShowRegisterCommand = new RelayCommand(() => SetMode(register: true), () => !IsBusy);
        SubmitCommand = new AsyncRelayCommand(() => RunAsync(SubmitAsync, IsRegisterMode ? RegisteringDescription : SigningInDescription),
            OnUnexpectedErrorAsync, () => !IsBusy && ShowForm);
        LogoutCommand = new AsyncRelayCommand(() => RunAsync(LogoutAsync, SigningOutDescription), OnUnexpectedErrorAsync,
            () => !IsBusy && IsSignedIn);
        RetryCommand = new AsyncRelayCommand(InitializeAsync, OnUnexpectedErrorAsync, () => !IsBusy);
        ForgotPasswordCommand = new AsyncRelayCommand(OpenPasswordResetAsync, OnPasswordResetNavigationErrorAsync,
            () => !IsBusy && ShowForm);
        EmailConfirmation = new EmailConfirmationCard(accounts, time ?? TimeProvider.System, resendTimes);
        EmailConfirmation.CooldownChanged += OnEmailConfirmationCooldownChanged;
        SendConfirmationCodeCommand = new AsyncRelayCommand(() => RunAsync(SendConfirmationCodeAsync, SendingCodeDescription),
            OnUnexpectedErrorAsync, () => !IsBusy && ShowEmailConfirmation && EmailConfirmation.CanSend);
        ConfirmEmailCommand = new AsyncRelayCommand(() => RunAsync(ConfirmEmailAsync, ConfirmingEmailDescription),
            OnUnexpectedErrorAsync, () => !IsBusy && ShowEmailConfirmation);
    }

    /// <summary>Cuenta con la que se ha entrado en este dispositivo, o null.</summary>
    public AccountInfo? Account
    {
        get => _account;
        private set
        {
            var previousId = _account?.AccountId;
            if (!SetProperty(ref _account, value)) return;
            // Otra cuenta o sesión cerrada: el código escrito era de la anterior; la espera pasa a la de la nueva cuenta.
            if (value?.AccountId != previousId) EmailConfirmation.SetAccount(value?.AccountId);
            NotifyState();
        }
    }

    public bool IsSignedIn => _loaded && Account is not null;
    /// <summary>Formulario de entrar o crear cuenta (solo sin sesión y tras leer el estado).</summary>
    public bool ShowForm => _loaded && Account is null;
    /// <summary>No se pudo leer el estado local de la cuenta: se muestra «Reintentar».</summary>
    public bool ShowRetry => _loadFailed && !IsBusy;
    /// <summary>Sin operación en curso: los campos y el selector se pueden editar.</summary>
    public bool IsIdle => !IsBusy;
    public string AccountDisplayName => Account?.DisplayName ?? string.Empty;
    public string AccountEmail => Account?.Email ?? string.Empty;

    /// <summary>Tarjeta «Confirma tu correo»: con sesión y el correo sin confirmar.</summary>
    public bool ShowEmailConfirmation => IsSignedIn && Account is { EmailConfirmed: false };

    /// <summary>Código, mensajes y espera de la tarjeta «Confirma tu correo».</summary>
    public EmailConfirmationCard EmailConfirmation { get; }

    /// <summary>Confirmación de la última acción («Contraseña cambiada…», «Correo confirmado.»).</summary>
    public string? Notice
    {
        get => _notice;
        private set { if (SetProperty(ref _notice, value)) OnPropertyChanged(nameof(HasNotice)); }
    }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    public bool IsRegisterMode
    {
        get => _isRegisterMode;
        private set
        {
            if (!SetProperty(ref _isRegisterMode, value)) return;
            OnPropertyChanged(nameof(IsLoginMode));
            OnPropertyChanged(nameof(SubmitText));
            OnPropertyChanged(nameof(SubmitHint));
        }
    }

    public bool IsLoginMode => !IsRegisterMode;
    public string SubmitText => IsRegisterMode ? AppResources.Account_Register : AppResources.Account_SignIn;
    public string SubmitHint => IsRegisterMode
        ? AppResources.Account_RegisterSubmitHint
        : AppResources.Account_SignInSubmitHint;
    /// <summary>Pista de la contraseña del alta (en el acceso se ofrece «¿Has olvidado la contraseña?»).</summary>
    public string PasswordHelp => RegisterPasswordHelp;

    public string Email
    {
        get => _email;
        set => SetProperty(ref _email, value ?? string.Empty);
    }

    /// <summary>Solo vive mientras se escribe: se borra tras entrar o crear la cuenta y al salir de la página.</summary>
    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value ?? string.Empty);
    }

    /// <summary>Nombre visible de la cuenta nueva; se prerrellena con el alias local, que no cambia.</summary>
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value ?? string.Empty);
    }

    public string? EmailError
    {
        get => _emailError;
        private set { if (SetProperty(ref _emailError, value)) OnPropertyChanged(nameof(HasEmailError)); }
    }

    public string? PasswordError
    {
        get => _passwordError;
        private set { if (SetProperty(ref _passwordError, value)) OnPropertyChanged(nameof(HasPasswordError)); }
    }

    public string? DisplayNameError
    {
        get => _displayNameError;
        private set { if (SetProperty(ref _displayNameError, value)) OnPropertyChanged(nameof(HasDisplayNameError)); }
    }

    public bool HasEmailError => !string.IsNullOrEmpty(EmailError);
    public bool HasPasswordError => !string.IsNullOrEmpty(PasswordError);
    public bool HasDisplayNameError => !string.IsNullOrEmpty(DisplayNameError);

    public RelayCommand ShowLoginCommand { get; }
    public RelayCommand ShowRegisterCommand { get; }
    public AsyncRelayCommand SubmitCommand { get; }
    public AsyncRelayCommand LogoutCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }
    /// <summary>Abre «Privacidad» (solicitudes, bloqueados y eliminar cuenta). Solo con sesión.</summary>
    public AsyncRelayCommand OpenPrivacyCommand { get; }
    /// <summary>Abre «Recuperar la contraseña» con el email escrito. Solo sin sesión.</summary>
    public AsyncRelayCommand ForgotPasswordCommand { get; }
    /// <summary>Tarjeta «Confirma tu correo»: pide un código (con 60 s de espera entre envíos).</summary>
    public AsyncRelayCommand SendConfirmationCodeCommand { get; }
    /// <summary>Tarjeta «Confirma tu correo»: confirma con el código escrito.</summary>
    public AsyncRelayCommand ConfirmEmailCommand { get; }

    /// <summary>Descripción accesible del indicador de carga según la operación en curso.</summary>
    public string BusyDescription
    {
        get => _busyDescription;
        private set => SetProperty(ref _busyDescription, value);
    }

    /// <summary>
    /// Lee el estado local de la cuenta (sin red) y, sin sesión, prerrellena el nombre visible con el alias.
    /// Si hay una operación en curso (la página reaparece antes de que termine), la lectura se hace al acabar esta.
    /// </summary>
    public Task InitializeAsync()
    {
        EmailConfirmation.Resume();
        if (!IsBusy) return RunAsync(LoadAsync, CheckingDescription, reloadIfCancelled: false);
        _reloadWhenIdle = true;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Al salir de la página (navegación; MAUI no lo llama al pasar la app a segundo plano): cancela la operación en
    /// curso (su resultado ya no se aplica; el estado se vuelve a leer al terminar) y borra la contraseña.
    /// </summary>
    public void Suspend()
    {
        _operationCts?.Cancel();
        Password = string.Empty;
        // Libera el temporizador de la espera; no es IDisposable a propósito: el contenedor retendría cada instancia
        // Transient hasta cerrar la app.
        EmailConfirmation.Suspend();
    }

    /// <summary>
    /// Parámetros de vuelta a «Cuenta» tras cambiar la contraseña con un código. Son de un solo uso
    /// (<see cref="ShellNavigationQueryParameters"/>) y llevan un testigo único: aunque se volvieran a aplicar, el aviso
    /// y el email solo se aplican la primera vez.
    /// </summary>
    public static ShellNavigationQueryParameters BuildPasswordChangedParameters(string email) => new()
    {
        [EmailParameter] = email,
        [PasswordChangedParameter] = new PasswordChangedToken()
    };

    /// <summary>Abre «Cuenta» en «Entrar» (<paramref name="signIn"/>) o en «Crear cuenta», con un parámetro de un solo uso.</summary>
    public static Task OpenAsync(INavigationService navigation, bool signIn) => signIn
        ? navigation.GoToAsync(Route, new ShellNavigationQueryParameters { [SignInParameter] = true })
        : navigation.GoToAsync(Route);

    /// <summary>
    /// Apertura desde «Ya tengo cuenta» (<see cref="SignInParameter"/>): formulario de acceso.
    /// Vuelta desde «Recuperar la contraseña»: formulario de acceso con el email ya escrito y el aviso. Se ignora si ya
    /// hay sesión (la página no ofrece la recuperación con sesión) y si ese mismo aviso ya se aplicó. La sesión de esa
    /// cuenta, si la había, ya la cerró el servicio; al aparecer la página se vuelve a leer el estado.
    /// </summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue(SignInParameter, out var signIn) && signIn is true && !IsBusy) IsRegisterMode = false;
        if (!query.TryGetValue(PasswordChangedParameter, out var value) || value is not PasswordChangedToken token) return;
        if (ReferenceEquals(token, _appliedPasswordChange) || IsSignedIn) return;
        _appliedPasswordChange = token;
        if (query.TryGetValue(EmailParameter, out var email) && email is string text) Email = AccountRules.NormalizeEmail(text);
        Password = string.Empty;
        if (!IsBusy) IsRegisterMode = false;
        ClearErrors();
        Notice = PasswordChangedNotice;
    }

    private Task OpenPasswordResetAsync()
    {
        if (IsBusy || !ShowForm) return Task.CompletedTask;
        Notice = null;
        var email = AccountRules.NormalizeEmail(Email);
        return _navigation.GoToAsync(PasswordResetViewModel.Route,
            new Dictionary<string, object> { [PasswordResetViewModel.EmailParameter] = email });
    }

    /// <summary>Pide un código de confirmación. Si el servidor dice que ya estaba confirmado, la tarjeta desaparece.</summary>
    private async Task SendConfirmationCodeAsync(CancellationToken token)
    {
        if (!ShowEmailConfirmation) return;
        ErrorMessage = null;
        Notice = null;
        var result = await EmailConfirmation.SendAsync(token);
        if (result is null || token.IsCancellationRequested) return;
        if (result is { IsSuccess: true, Account: { EmailConfirmed: true } confirmed })
        {
            Account = confirmed;
            SetNotice(EmailAlreadyConfirmedNotice);
            return;
        }
        await ApplyConfirmationFailureAsync(result, token);
    }

    private async Task ConfirmEmailAsync(CancellationToken token)
    {
        if (!ShowEmailConfirmation) return;
        ErrorMessage = null;
        Notice = null;
        var result = await EmailConfirmation.ConfirmAsync(token);
        if (token.IsCancellationRequested) return;
        if (result is { IsSuccess: true, Account: { } account })
        {
            Account = account;
            SetNotice(EmailConfirmedNotice);
            return;
        }
        if (result is not null) await ApplyConfirmationFailureAsync(result, token);
        else if (EmailConfirmation.Announcement is { } local) _announcer.Announce(local);
    }

    /// <summary>Sesión cerrada o caducada: mensaje general y relectura; el resto ya está en la tarjeta.</summary>
    private async Task ApplyConfirmationFailureAsync(AccountResult result, CancellationToken token)
    {
        if (EmailConfirmationCard.IsSessionFailure(result))
        {
            ErrorMessage = DescribeFailure(result);
            await RefreshAccountAsync(token);
            if (!token.IsCancellationRequested) _announcer.Announce(ErrorMessage);
            return;
        }
        if (EmailConfirmation.Announcement is { } message) _announcer.Announce(message);
    }

    private void SetNotice(string message)
    {
        Notice = message;
        _announcer.Announce(message);
    }

    private void OnEmailConfirmationCooldownChanged(object? sender, EventArgs e) =>
        SendConfirmationCodeCommand.NotifyCanExecuteChanged();

    /// <summary>
    /// Ejecuta una operación con su propio <see cref="CancellationTokenSource"/>, que cancela <see cref="Suspend"/>.
    /// La reentrada la impiden <see cref="BaseViewModel.IsBusy"/> y los propios comandos. Si la operación se canceló o la
    /// página reapareció mientras tanto, al terminar se vuelve a leer el estado real de la cuenta (lectura local).
    /// </summary>
    private async Task RunAsync(Func<CancellationToken, Task> operation, string busyDescription, bool reloadIfCancelled = true)
    {
        if (IsBusy) return;
        bool cancelled;
        using (var cts = new CancellationTokenSource())
        {
            _operationCts = cts;
            BusyDescription = busyDescription;
            SetBusy(true);
            try
            {
                await operation(cts.Token);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                _logger.LogDebug("Operación de cuenta cancelada al salir de la página.");
            }
            finally
            {
                if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
                cancelled = cts.IsCancellationRequested;
                SetBusy(false);
            }
        }

        if ((cancelled && reloadIfCancelled) || _reloadWhenIdle)
        {
            _reloadWhenIdle = false;
            await RunAsync(LoadAsync, CheckingDescription, reloadIfCancelled: false);
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        ErrorMessage = null;
        AccountInfo? account;
        try
        {
            account = await _accounts.GetCurrentAsync(token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "No se pudo leer el estado local de la cuenta.");
            if (token.IsCancellationRequested) return;
            _loadFailed = true;
            ErrorMessage = LoadErrorMessage;
            NotifyState();
            return;
        }
        if (account is null) await PrefillDisplayNameAsync();
        if (token.IsCancellationRequested) return;
        _loadFailed = false;
        _loaded = true;
        Account = account;
        NotifyState();
    }

    /// <summary>Una sola vez por página: no pisa lo que la persona ya haya escrito. Un fallo deja el campo vacío.</summary>
    private async Task PrefillDisplayNameAsync()
    {
        if (_displayNamePrefilled) return;
        _displayNamePrefilled = true;
        try
        {
            var alias = (await _db.GetLocalProfileAsync()).Alias;
            if (DisplayName.Length == 0 && !string.IsNullOrWhiteSpace(alias))
                DisplayName = AccountRules.NormalizeDisplayName(alias);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo leer el alias local para prerrellenar el nombre visible.");
        }
    }

    private void SetMode(bool register)
    {
        if (IsBusy) return;
        IsRegisterMode = register;
        ClearErrors();
        Notice = null;
    }

    private async Task SubmitAsync(CancellationToken token)
    {
        if (!ShowForm) return;
        ClearErrors();
        Notice = null;
        if (ValidateLocally())
        {
            var result = IsRegisterMode ? await RegisterAsync(token) : await LoginAsync(token);
            if (token.IsCancellationRequested) return;
            if (result is not null) await ApplyResultAsync(result, token);
        }
        // El mensaje general también llega al lector de pantalla; los de cada campo se leen al recorrer el formulario.
        if (HasError && !token.IsCancellationRequested) _announcer.Announce(ErrorMessage!);
    }

    /// <summary>Las mismas reglas que el servicio, para marcar cada campo sin llamar al servidor.</summary>
    private bool ValidateLocally()
    {
        EmailError = AccountRules.ValidateEmail(AccountRules.NormalizeEmail(Email));
        PasswordError = IsRegisterMode
            ? AccountRules.ValidatePassword(Password)
            : Password.Length == 0 ? PasswordRequiredMessage
            : Password.Length > AccountRules.PasswordMaxLength ? AccountRules.ValidatePassword(Password)
            : null;
        DisplayNameError = IsRegisterMode ? AccountRules.ValidateDisplayName(AccountRules.NormalizeDisplayName(DisplayName)) : null;
        if (!HasEmailError && !HasPasswordError && !HasDisplayNameError) return true;
        ErrorMessage = CheckFieldsMessage;
        return false;
    }

    /// <summary>Alta. Si el dispositivo estuvo vinculado a otra cuenta, pide confirmación y repite (no se llamó al servidor).</summary>
    private async Task<AccountResult?> RegisterAsync(CancellationToken token)
    {
        var result = await _accounts.RegisterAsync(Email, Password, DisplayName, confirmAccountSwitch: false, token);
        if (result.Status != AccountResultStatus.AccountSwitchRequired || token.IsCancellationRequested) return result;
        if (!await _dialogs.ConfirmAsync(RegisterSwitchTitle, RegisterSwitchMessage, RegisterSwitchAccept)) return null;
        if (token.IsCancellationRequested) return null;
        return await _accounts.RegisterAsync(Email, Password, DisplayName, confirmAccountSwitch: true, token);
    }

    /// <summary>
    /// Acceso. Con otra cuenta distinta de la última vinculada, el servicio retiene el acceso hasta confirmar: se
    /// confirma o se descarta siempre, también si la página desaparece mientras tanto.
    /// </summary>
    private async Task<AccountResult?> LoginAsync(CancellationToken token)
    {
        var result = await _accounts.LoginAsync(Email, Password, token);
        if (result.Status != AccountResultStatus.AccountSwitchRequired || result.PendingSwitch is not { } pending) return result;
        if (token.IsCancellationRequested)
        {
            await _accounts.CancelAccountSwitchAsync(pending);
            return null;
        }
        var confirmed = await _dialogs.ConfirmAsync(LoginSwitchTitle, BuildLoginSwitchMessage(pending.Account), LoginSwitchAccept);
        if (!confirmed || token.IsCancellationRequested)
        {
            await _accounts.CancelAccountSwitchAsync(pending);
            if (!token.IsCancellationRequested) ErrorMessage = SwitchCancelledMessage;
            return null;
        }
        try
        {
            return await _accounts.ConfirmAccountSwitchAsync(pending, token);
        }
        catch (OperationCanceledException)
        {
            await _accounts.CancelAccountSwitchAsync(pending);
            throw;
        }
    }

    /// <summary>«…Vas a entrar como Ana (ana@correo.es) y el dispositivo quedará vinculado a esa cuenta…».</summary>
    internal static string BuildLoginSwitchMessage(AccountInfo account)
    {
        var who = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Email : $"{account.DisplayName} ({account.Email})";
        return string.Format(CultureInfo.CurrentCulture, AppResources.Account_LoginSwitchMessage, who);
    }

    private async Task ApplyResultAsync(AccountResult result, CancellationToken token)
    {
        switch (result.Status)
        {
            case AccountResultStatus.Success when result.Account is { } account:
                var registered = IsRegisterMode;
                Password = string.Empty;
                ClearErrors();
                Account = account;
                // Tras el alta el servidor ya envió un código de confirmación: empieza su espera.
                if (registered && !account.EmailConfirmed) EmailConfirmation.MarkCodeSentOnRegister();
                _announcer.Announce(string.Format(CultureInfo.CurrentCulture, registered
                    ? AppResources.Account_RegisteredAnnouncement
                    : AppResources.Account_SignedInAnnouncement, DescribeAccount(account)));
                break;
            case AccountResultStatus.ValidationFailed:
                ApplyFieldErrors(result.FieldErrors);
                break;
            case AccountResultStatus.EmailTaken:
                EmailError = EmailTakenMessage;
                ErrorMessage = CheckFieldsMessage;
                break;
            case AccountResultStatus.SessionExpired:
            case AccountResultStatus.NotSignedIn:
                ErrorMessage = DescribeFailure(result);
                await RefreshAccountAsync(token);
                break;
            default:
                ErrorMessage = DescribeFailure(result);
                break;
        }
    }

    /// <summary>Errores por campo junto a cada campo; las claves desconocidas, en el mensaje general.</summary>
    private void ApplyFieldErrors(IReadOnlyDictionary<string, IReadOnlyList<string>> errors)
    {
        var unknown = false;
        foreach (var (field, messages) in errors)
        {
            var message = messages.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));
            if (string.Equals(field, AccountFields.Email, StringComparison.OrdinalIgnoreCase)) EmailError = message ?? CheckDataMessage;
            else if (string.Equals(field, AccountFields.Password, StringComparison.OrdinalIgnoreCase)) PasswordError = message ?? CheckDataMessage;
            else if (string.Equals(field, AccountFields.DisplayName, StringComparison.OrdinalIgnoreCase) && IsRegisterMode)
                DisplayNameError = message ?? CheckDataMessage;
            else unknown = true;
        }
        ErrorMessage = unknown || (!HasEmailError && !HasPasswordError && !HasDisplayNameError) ? CheckDataMessage : CheckFieldsMessage;
    }

    /// <summary>Mensaje en español, sin detalles técnicos, para cada resultado fallido.</summary>
    internal static string DescribeFailure(AccountResult result) => result.Status switch
    {
        AccountResultStatus.ValidationFailed => CheckDataMessage,
        AccountResultStatus.EmailTaken => EmailTakenMessage,
        AccountResultStatus.InvalidCredentials => InvalidCredentialsMessage,
        AccountResultStatus.LockedOut => LockedOutMessage,
        AccountResultStatus.NoNetwork => NoNetworkMessage,
        AccountResultStatus.ServerNotConfigured => ServerNotConfiguredMessage,
        AccountResultStatus.ServerUnavailable => ServerUnavailableMessage,
        AccountResultStatus.TooManyRequests => DescribeTooManyRequests(result.RetryAfter),
        AccountResultStatus.StorageFailed => StorageFailedMessage,
        AccountResultStatus.SessionExpired => SessionExpiredMessage,
        AccountResultStatus.AccountSwitchExpired => SwitchExpiredMessage,
        AccountResultStatus.NotSignedIn => NotSignedInMessage,
        _ => UnexpectedErrorMessage
    };

    /// <summary>«Demasiados intentos. Espera 30 segundos y vuelve a probar.» o «… 2 minutos …» (redondeado hacia arriba).</summary>
    internal static string DescribeTooManyRequests(TimeSpan? retryAfter)
    {
        if (retryAfter is not { } wait || wait <= TimeSpan.Zero) return TooManyRequestsMessage;
        string amount;
        if (wait < TimeSpan.FromMinutes(1))
        {
            var seconds = (int)Math.Ceiling(wait.TotalSeconds);
            amount = seconds == 1
                ? AppResources.Account_Seconds_One
                : string.Format(CultureInfo.CurrentCulture, AppResources.Account_Seconds_Other, seconds);
        }
        else
        {
            var minutes = (int)Math.Min(int.MaxValue, Math.Ceiling(wait.TotalMinutes));
            amount = minutes == 1
                ? AppResources.Account_Minutes_One
                : string.Format(CultureInfo.CurrentCulture, AppResources.Account_Minutes_Other, minutes);
        }
        return string.Format(CultureInfo.CurrentCulture, AppResources.Account_TooManyRequestsWait, amount);
    }

    private async Task LogoutAsync(CancellationToken token)
    {
        if (!IsSignedIn) return;
        ErrorMessage = null;
        Notice = null;
        if (!await _dialogs.ConfirmAsync(LogoutTitle, LogoutMessage, LogoutAccept)) return;
        if (token.IsCancellationRequested) return;
        var previousEmail = Account?.Email ?? string.Empty;
        // El cierre local no se puede cancelar; si la página ya no está, no se toca su estado.
        await _accounts.LogoutAsync();
        if (token.IsCancellationRequested) return;
        Account = null;
        Email = previousEmail;
        Password = string.Empty;
        ClearErrors();
        IsRegisterMode = false;
        await PrefillDisplayNameAsync();
        _announcer.Announce(LoggedOutAnnouncement);
    }

    /// <summary>Tras una sesión caducada: el servicio ya la borró en local; se vuelve a leer.</summary>
    private async Task RefreshAccountAsync(CancellationToken token)
    {
        var account = await _accounts.GetCurrentAsync(token);
        if (!token.IsCancellationRequested) Account = account;
    }

    private static string DescribeAccount(AccountInfo account) =>
        string.IsNullOrWhiteSpace(account.DisplayName) ? account.Email : account.DisplayName;

    private void ClearErrors()
    {
        EmailError = null;
        PasswordError = null;
        DisplayNameError = null;
        ErrorMessage = null;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(ShowRetry));
        ShowLoginCommand.NotifyCanExecuteChanged();
        ShowRegisterCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        LogoutCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        OpenPrivacyCommand.NotifyCanExecuteChanged();
        ForgotPasswordCommand.NotifyCanExecuteChanged();
        SendConfirmationCodeCommand.NotifyCanExecuteChanged();
        ConfirmEmailCommand.NotifyCanExecuteChanged();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(ShowForm));
        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(AccountDisplayName));
        OnPropertyChanged(nameof(AccountEmail));
        OnPropertyChanged(nameof(ShowEmailConfirmation));
        SubmitCommand.NotifyCanExecuteChanged();
        LogoutCommand.NotifyCanExecuteChanged();
        OpenPrivacyCommand.NotifyCanExecuteChanged();
        ForgotPasswordCommand.NotifyCanExecuteChanged();
        SendConfirmationCodeCommand.NotifyCanExecuteChanged();
        ConfirmEmailCommand.NotifyCanExecuteChanged();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en la pantalla de cuenta.");
        ErrorMessage = UnexpectedErrorMessage;
        return Task.CompletedTask;
    }

    private Task OnPasswordResetNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir la recuperación de la contraseña desde Cuenta.");
        ErrorMessage = OpenPasswordResetFailedMessage;
        return Task.CompletedTask;
    }

    private Task OnNavigationErrorAsync(Exception ex)
    {
        _logger.LogWarning(ex, "No se pudo abrir Privacidad desde Cuenta.");
        ErrorMessage = OpenPrivacyFailedMessage;
        return Task.CompletedTask;
    }
}

/// <summary>Testigo único del parámetro «contraseña cambiada» (ver <see cref="AccountViewModel.BuildPasswordChangedParameters"/>).</summary>
public sealed class PasswordChangedToken;
