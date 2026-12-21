using System.Globalization;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// Estado de la tarjeta «Confirma tu correo» de «Cuenta» (parte de <see cref="AccountViewModel"/>, que decide cuándo se
/// ve y aplica la cuenta devuelta): campo del código, sus errores, la confirmación del envío y la espera de 60 s entre
/// envíos. No ejecuta nada por su cuenta: el ViewModel llama a <see cref="SendAsync"/> y <see cref="ConfirmAsync"/>
/// dentro de su operación (con su <see cref="BaseViewModel.IsBusy"/> y su cancelación).
/// </summary>
public sealed class EmailConfirmationCard : ObservableObject, IDisposable
{
    public static string CodeSentNotice => AppResources.EmailConfirmation_CodeSent;
    public static string InvalidCodeMessage => PasswordResetViewModel.InvalidCodeMessage;

    private readonly IAccountService _accounts;
    private string _code = string.Empty;
    private string? _codeError;
    private string? _errorMessage;
    private string? _notice;

    public EmailConfirmationCard(IAccountService accounts, TimeProvider time, CodeResendRegistry? resendTimes = null)
    {
        _accounts = accounts;
        Cooldown = new CodeResendCooldown(time, resendTimes);
        Cooldown.Changed += OnCooldownChanged;
    }

    /// <summary>Cambia la espera entre envíos (el ViewModel actualiza el comando «Enviar código»).</summary>
    public event EventHandler? CooldownChanged;

    internal CodeResendCooldown Cooldown { get; }

    public string Code
    {
        get => _code;
        set => SetProperty(ref _code, value ?? string.Empty);
    }

    public string? CodeError
    {
        get => _codeError;
        private set { if (SetProperty(ref _codeError, value)) OnPropertyChanged(nameof(HasCodeError)); }
    }

    public bool HasCodeError => !string.IsNullOrEmpty(CodeError);

    /// <summary>Fallo del último envío o confirmación (red, servidor, límite de peticiones…).</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string? Notice
    {
        get => _notice;
        private set { if (SetProperty(ref _notice, value)) OnPropertyChanged(nameof(HasNotice)); }
    }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    public bool CanSend => !Cooldown.IsActive;

    /// <summary>«Enviar código» o, durante la espera, «Enviar código (45 s)».</summary>
    public string SendText => Cooldown.IsActive
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Account_SendCodeCountdown, Cooldown.RemainingSeconds)
        : AppResources.Account_SendCode;

    public string SendHint => Cooldown.IsActive
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Account_ResendWaitHint, Cooldown.RemainingSeconds)
        : AppResources.Account_SendCodeHint;

    /// <summary>
    /// Pide un código. Devuelve el resultado para que el ViewModel aplique la cuenta o la sesión caducada; los demás
    /// fallos quedan en <see cref="ErrorMessage"/>. Null si no se llamó al servidor (espera en curso).
    /// </summary>
    public async Task<AccountResult?> SendAsync(CancellationToken token)
    {
        if (Cooldown.IsActive) return null;
        ClearMessages();
        var result = await _accounts.RequestEmailConfirmationAsync(token);
        if (token.IsCancellationRequested) return result;
        if (result.IsSuccess)
        {
            if (result.Account is not { EmailConfirmed: true })
            {
                Notice = CodeSentNotice;
                Cooldown.Start();
            }
        }
        else if (!IsSessionFailure(result)) ErrorMessage = AccountViewModel.DescribeFailure(result);
        return result;
    }

    /// <summary>
    /// Confirma con el código escrito. Null si la validación local falla (sin llamar al servidor). Con éxito borra el
    /// código y la espera; los fallos del código van bajo el campo y el resto en <see cref="ErrorMessage"/>.
    /// </summary>
    public async Task<AccountResult?> ConfirmAsync(CancellationToken token)
    {
        ClearMessages();
        var code = AccountRules.NormalizeCode(Code);
        CodeError = AccountRules.ValidateCode(code);
        if (HasCodeError) return null;
        var result = await _accounts.ConfirmEmailAsync(code, token);
        if (token.IsCancellationRequested) return result;
        switch (result.Status)
        {
            case AccountResultStatus.Success:
                Reset();
                break;
            case AccountResultStatus.InvalidCode:
                CodeError = InvalidCodeMessage;
                break;
            case AccountResultStatus.ValidationFailed:
                CodeError = result.FieldErrors
                    .Where(e => string.Equals(e.Key, AccountFields.Code, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(e => e.Value).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? AccountViewModel.CheckDataMessage;
                break;
            default:
                if (!IsSessionFailure(result)) ErrorMessage = AccountViewModel.DescribeFailure(result);
                break;
        }
        return result;
    }

    /// <summary>Lo que hay que leer en voz alta tras la última operación, o null.</summary>
    public string? Announcement => ErrorMessage ?? CodeError ?? Notice;

    /// <summary>Correo confirmado: borra lo escrito, los mensajes y la espera mostrada.</summary>
    public void Reset()
    {
        Code = string.Empty;
        ClearMessages();
        Cooldown.Reset();
    }

    /// <summary>
    /// Cambia la cuenta de la tarjeta (null sin sesión): borra lo escrito y los mensajes y pasa a la espera recordada de
    /// esa cuenta, si la hay.
    /// </summary>
    public void SetAccount(Guid? accountId)
    {
        Code = string.Empty;
        ClearMessages();
        Cooldown.Bind(accountId is { } id ? CodeResendRegistry.EmailConfirmationKey(id) : null);
    }

    /// <summary>
    /// Tras crear la cuenta: el servidor ya envió un código de confirmación, así que empieza la espera de 60 s (si no,
    /// «Enviar código» dejaría pedir otro que el servidor no enviaría).
    /// </summary>
    public void MarkCodeSentOnRegister()
    {
        Notice = CodeSentNotice;
        Cooldown.Start();
    }

    public void Resume() => Cooldown.Resume();

    public void Suspend() => Cooldown.Suspend();

    public void Dispose() => Cooldown.Dispose();

    /// <summary>Sin sesión o sesión caducada: lo gestiona el ViewModel (mensaje general y relectura de la cuenta).</summary>
    internal static bool IsSessionFailure(AccountResult result) =>
        result.Status is AccountResultStatus.NotSignedIn or AccountResultStatus.SessionExpired;

    private void ClearMessages()
    {
        CodeError = null;
        ErrorMessage = null;
        Notice = null;
    }

    private void OnCooldownChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(SendText));
        OnPropertyChanged(nameof(SendHint));
        CooldownChanged?.Invoke(this, EventArgs.Empty);
    }
}
