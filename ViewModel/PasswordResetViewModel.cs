using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>PasswordResetPage</c> («Recuperar la contraseña»), abierta desde «¿Has olvidado la contraseña?» en
/// «Cuenta» con el email ya escrito (<see cref="EmailParameter"/>).
/// <list type="number">
/// <item><description>Email y «Enviar código».</description></item>
/// <item><description>Código de 6 números, contraseña nueva y «Cambiar contraseña»; «Reenviar código» con 60 s de espera
/// entre envíos y «Usar otro correo», que vuelve al paso 1.</description></item>
/// </list>
/// Con éxito no se entra: se vuelve a «Cuenta» con el email escrito y el aviso de contraseña cambiada. Una operación a la
/// vez (<see cref="BaseViewModel.IsBusy"/>); al salir de la página se cancela y se borra la contraseña nueva.
/// </summary>
public sealed class PasswordResetViewModel : BaseViewModel, IQueryAttributable
{
    /// <summary>Ruta de detalle de Shell.</summary>
    public const string Route = "recuperar-contrasena";
    /// <summary>Parámetro de navegación con el email escrito en «Cuenta» (puede faltar o estar vacío).</summary>
    public const string EmailParameter = "email";

    public static string CodeSentMessage => AppResources.PasswordReset_CodeSent;
    public static string CodeResentNotice => AppResources.PasswordReset_CodeResent;
    public static string InvalidCodeMessage => AppResources.PasswordReset_InvalidCode;
    /// <summary>
    /// Ayuda tras un código fallido o un reenvío: el servidor limita los envíos y los fallos por cuenta y hora. No revela
    /// si la cuenta existe (se muestra igual en los dos casos).
    /// </summary>
    public static string DeliveryHelpMessage => AppResources.PasswordReset_DeliveryHelp;
    public static string BackToAccountFailedMessage => AppResources.PasswordReset_BackToAccountFailed;

    public static string SendingDescription => AppResources.Account_SendingCodeDescription;
    public static string ChangingDescription => AppResources.PasswordReset_ChangingDescription;

    private readonly IAccountService _accounts;
    private readonly INavigationService _navigation;
    private readonly IAccessibilityAnnouncer _announcer;
    private readonly ILogger<PasswordResetViewModel> _logger;
    private CancellationTokenSource? _operationCts;
    private bool _isCodeStep;
    private string _busyDescription = SendingDescription;
    private string _email = string.Empty;
    private string _sentToEmail = string.Empty;
    private string _code = string.Empty;
    private string _newPassword = string.Empty;
    private string? _emailError;
    private string? _codeError;
    private string? _newPasswordError;
    private string? _notice;
    private bool _showDeliveryHelp;

    public PasswordResetViewModel(IAccountService accounts, INavigationService navigation, IAccessibilityAnnouncer announcer,
        ILogger<PasswordResetViewModel> logger, TimeProvider? time = null, CodeResendRegistry? resendTimes = null)
    {
        _accounts = accounts;
        _navigation = navigation;
        _announcer = announcer;
        _logger = logger;
        Cooldown = new CodeResendCooldown(time ?? TimeProvider.System, resendTimes);
        Cooldown.Changed += OnCooldownChanged;
        SendCodeCommand = new AsyncRelayCommand(() => RunAsync(SendCodeAsync, SendingDescription), OnUnexpectedErrorAsync,
            () => !IsBusy && !IsCodeStep);
        ResendCodeCommand = new AsyncRelayCommand(() => RunAsync(ResendCodeAsync, SendingDescription), OnUnexpectedErrorAsync,
            () => !IsBusy && IsCodeStep && !Cooldown.IsActive);
        ResetPasswordCommand = new AsyncRelayCommand(() => RunAsync(ResetPasswordAsync, ChangingDescription), OnUnexpectedErrorAsync,
            () => !IsBusy && IsCodeStep);
        UseAnotherEmailCommand = new RelayCommand(UseAnotherEmail, () => !IsBusy && IsCodeStep);
    }

    /// <summary>Espera entre envíos; se libera al salir de la página.</summary>
    internal CodeResendCooldown Cooldown { get; }

    /// <summary>Paso 2: ya se pidió el código.</summary>
    public bool IsCodeStep
    {
        get => _isCodeStep;
        private set
        {
            if (!SetProperty(ref _isCodeStep, value)) return;
            OnPropertyChanged(nameof(IsEmailStep));
            NotifyCommands();
        }
    }

    public bool IsEmailStep => !IsCodeStep;
    public bool IsIdle => !IsBusy;

    public string BusyDescription
    {
        get => _busyDescription;
        private set => SetProperty(ref _busyDescription, value);
    }

    public string Email
    {
        get => _email;
        set => SetProperty(ref _email, value ?? string.Empty);
    }

    /// <summary>Correo al que se pidió el código (normalizado): lo usan el reenvío y el cambio de contraseña.</summary>
    public string SentToEmail
    {
        get => _sentToEmail;
        private set => SetProperty(ref _sentToEmail, value);
    }

    public string Code
    {
        get => _code;
        set => SetProperty(ref _code, value ?? string.Empty);
    }

    /// <summary>Solo vive mientras se escribe: se borra al terminar y al salir de la página.</summary>
    public string NewPassword
    {
        get => _newPassword;
        set => SetProperty(ref _newPassword, value ?? string.Empty);
    }

    /// <summary>La misma pista que el alta.</summary>
    public string PasswordHelp => AccountViewModel.RegisterPasswordHelp;

    public string? EmailError
    {
        get => _emailError;
        private set { if (SetProperty(ref _emailError, value)) OnPropertyChanged(nameof(HasEmailError)); }
    }

    public string? CodeError
    {
        get => _codeError;
        private set { if (SetProperty(ref _codeError, value)) OnPropertyChanged(nameof(HasCodeError)); }
    }

    public string? NewPasswordError
    {
        get => _newPasswordError;
        private set { if (SetProperty(ref _newPasswordError, value)) OnPropertyChanged(nameof(HasNewPasswordError)); }
    }

    public bool HasEmailError => !string.IsNullOrEmpty(EmailError);
    public bool HasCodeError => !string.IsNullOrEmpty(CodeError);
    public bool HasNewPasswordError => !string.IsNullOrEmpty(NewPasswordError);

    /// <summary>Confirmación del reenvío.</summary>
    public string? Notice
    {
        get => _notice;
        private set { if (SetProperty(ref _notice, value)) OnPropertyChanged(nameof(HasNotice)); }
    }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    /// <summary>Muestra <see cref="DeliveryHelpMessage"/> bajo el código (tras un código fallido o un reenvío).</summary>
    public bool ShowDeliveryHelp
    {
        get => _showDeliveryHelp;
        private set => SetProperty(ref _showDeliveryHelp, value);
    }

    /// <summary>«Reenviar código» o, durante la espera, «Reenviar código (45 s)».</summary>
    public string ResendText => Cooldown.IsActive
        ? string.Format(CultureInfo.CurrentCulture, AppResources.PasswordReset_ResendCountdown, Cooldown.RemainingSeconds)
        : AppResources.PasswordReset_Resend;

    /// <summary>La cuenta atrás para lectores de pantalla.</summary>
    public string ResendHint => Cooldown.IsActive
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Account_ResendWaitHint, Cooldown.RemainingSeconds)
        : AppResources.PasswordReset_ResendHint;

    public AsyncRelayCommand SendCodeCommand { get; }
    public AsyncRelayCommand ResendCodeCommand { get; }
    public AsyncRelayCommand ResetPasswordCommand { get; }
    public RelayCommand UseAnotherEmailCommand { get; }

    /// <summary>El email de «Cuenta» solo se toma en el paso 1 y si no se ha escrito otro.</summary>
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (IsCodeStep || Email.Length > 0) return;
        if (query.TryGetValue(EmailParameter, out var value) && value is string email) Email = AccountRules.NormalizeEmail(email);
    }

    /// <summary>No hay nada que cargar: retoma la cuenta atrás si la página vuelve a aparecer.</summary>
    public Task InitializeAsync()
    {
        Cooldown.Resume();
        NotifyCooldown();
        return Task.CompletedTask;
    }

    /// <summary>Al salir de la página: cancela la operación en curso, borra la contraseña nueva y libera el temporizador.</summary>
    public void Suspend()
    {
        _operationCts?.Cancel();
        NewPassword = string.Empty;
        Cooldown.Suspend();
    }

    private async Task RunAsync(Func<CancellationToken, Task> operation, string busyDescription)
    {
        if (IsBusy) return;
        using var cts = new CancellationTokenSource();
        _operationCts = cts;
        BusyDescription = busyDescription;
        SetBusy(true);
        try
        {
            await operation(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _logger.LogDebug("Recuperación de la contraseña cancelada al salir de la página.");
        }
        finally
        {
            if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
            SetBusy(false);
        }
    }

    private async Task SendCodeAsync(CancellationToken token)
    {
        ClearMessages();
        var email = AccountRules.NormalizeEmail(Email);
        EmailError = AccountRules.ValidateEmail(email);
        if (HasEmailError)
        {
            _announcer.Announce(EmailError!);
            return;
        }
        var result = await _accounts.RequestPasswordResetAsync(email, token);
        if (token.IsCancellationRequested) return;
        if (result.IsSuccess)
        {
            SentToEmail = email;
            Code = string.Empty;
            IsCodeStep = true;
            // Si a este correo ya se pidió un código hace menos de 60 s (p. ej. se salió de la página y se volvió), el
            // servidor no envía otro: se sigue con la espera que quedaba en vez de reiniciarla.
            Cooldown.Bind(CodeResendRegistry.PasswordResetKey(email));
            if (!Cooldown.IsActive) Cooldown.Start();
            _announcer.Announce(CodeSentMessage);
            return;
        }
        if (result.Status == AccountResultStatus.ValidationFailed)
            EmailError = FieldError(result, AccountFields.Email) ?? AccountViewModel.CheckDataMessage;
        else ErrorMessage = AccountViewModel.DescribeFailure(result);
        _announcer.Announce(EmailError ?? ErrorMessage!);
    }

    private async Task ResendCodeAsync(CancellationToken token)
    {
        if (!IsCodeStep || Cooldown.IsActive) return;
        ClearMessages();
        var result = await _accounts.RequestPasswordResetAsync(SentToEmail, token);
        if (token.IsCancellationRequested) return;
        if (result.IsSuccess)
        {
            Cooldown.Start();
            Notice = CodeResentNotice;
            ShowDeliveryHelp = true;
            _announcer.Announce(CodeResentNotice);
            return;
        }
        ErrorMessage = result.Status == AccountResultStatus.ValidationFailed
            ? FieldError(result, AccountFields.Email) ?? AccountViewModel.CheckDataMessage
            : AccountViewModel.DescribeFailure(result);
        _announcer.Announce(ErrorMessage);
    }

    private async Task ResetPasswordAsync(CancellationToken token)
    {
        if (!IsCodeStep) return;
        ClearMessages();
        var code = AccountRules.NormalizeCode(Code);
        CodeError = AccountRules.ValidateCode(code);
        NewPasswordError = AccountRules.ValidatePassword(NewPassword);
        if (HasCodeError || HasNewPasswordError)
        {
            ErrorMessage = AccountViewModel.CheckFieldsMessage;
            _announcer.Announce(ErrorMessage);
            return;
        }
        var result = await _accounts.ResetPasswordAsync(SentToEmail, code, NewPassword, token);
        if (token.IsCancellationRequested) return;
        switch (result.Status)
        {
            case AccountResultStatus.Success:
                await FinishAsync();
                return;
            case AccountResultStatus.InvalidCode:
                CodeError = InvalidCodeMessage;
                ShowDeliveryHelp = true;
                break;
            case AccountResultStatus.ValidationFailed:
                ApplyFieldErrors(result);
                break;
            default:
                ErrorMessage = AccountViewModel.DescribeFailure(result);
                break;
        }
        _announcer.Announce(ErrorMessage ?? CodeError!);
    }

    /// <summary>
    /// Vuelve a «Cuenta» con el email escrito y el aviso. Si la navegación falla, el aviso se queda aquí para que la
    /// persona sepa que la contraseña sí cambió.
    /// </summary>
    private async Task FinishAsync()
    {
        var email = SentToEmail;
        NewPassword = string.Empty;
        Code = string.Empty;
        Cooldown.Reset();
        _announcer.Announce(AccountViewModel.PasswordChangedNotice);
        try
        {
            await _navigation.GoToAsync("..", AccountViewModel.BuildPasswordChangedParameters(email));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo volver a Cuenta tras cambiar la contraseña.");
            Notice = BackToAccountFailedMessage;
        }
    }

    /// <summary>Errores del servidor junto a cada campo; el del email (que ya no se edita), en el mensaje general.</summary>
    private void ApplyFieldErrors(AccountResult result)
    {
        CodeError = FieldError(result, AccountFields.Code);
        NewPasswordError = FieldError(result, AccountFields.NewPassword);
        var emailError = FieldError(result, AccountFields.Email);
        ErrorMessage = emailError ?? (HasCodeError || HasNewPasswordError
            ? AccountViewModel.CheckFieldsMessage
            : AccountViewModel.CheckDataMessage);
    }

    private static string? FieldError(AccountResult result, string field)
    {
        foreach (var (key, messages) in result.FieldErrors)
        {
            if (!string.Equals(key, field, StringComparison.OrdinalIgnoreCase)) continue;
            return messages.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? AccountViewModel.CheckDataMessage;
        }
        return null;
    }

    private void UseAnotherEmail()
    {
        if (IsBusy || !IsCodeStep) return;
        ClearMessages();
        Code = string.Empty;
        NewPassword = string.Empty;
        Email = SentToEmail;
        SentToEmail = string.Empty;
        Cooldown.Reset();
        ShowDeliveryHelp = false;
        IsCodeStep = false;
    }

    private void ClearMessages()
    {
        EmailError = null;
        CodeError = null;
        NewPasswordError = null;
        ErrorMessage = null;
        Notice = null;
    }

    private void OnCooldownChanged(object? sender, EventArgs e) => NotifyCooldown();

    private void NotifyCooldown()
    {
        OnPropertyChanged(nameof(ResendText));
        OnPropertyChanged(nameof(ResendHint));
        ResendCodeCommand.NotifyCanExecuteChanged();
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(IsIdle));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        SendCodeCommand.NotifyCanExecuteChanged();
        ResendCodeCommand.NotifyCanExecuteChanged();
        ResetPasswordCommand.NotifyCanExecuteChanged();
        UseAnotherEmailCommand.NotifyCanExecuteChanged();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado al recuperar la contraseña.");
        ErrorMessage = AccountViewModel.UnexpectedErrorMessage;
        return Task.CompletedTask;
    }
}
