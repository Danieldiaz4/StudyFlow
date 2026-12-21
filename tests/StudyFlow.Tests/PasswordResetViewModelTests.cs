using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>«Recuperar la contraseña»: pasos, validaciones, errores, espera de reenvío, doble pulsación y vuelta a «Cuenta».</summary>
public sealed class PasswordResetViewModelTests
{
    private const string Email = "ana@studyflow.test";
    private const string NewPassword = "Clave-Nueva-2026";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly PasswordResetViewModel _vm;

    public PasswordResetViewModelTests()
    {
        _vm = new PasswordResetViewModel(_accounts, _navigation, _announcer, NullLogger<PasswordResetViewModel>.Instance, _time);
    }

    private static AccountResult Ok() => new() { Status = AccountResultStatus.Success };

    private static AccountResult Failure(AccountResultStatus status, TimeSpan? retryAfter = null) =>
        new() { Status = status, RetryAfter = retryAfter };

    private async Task GoToCodeStepAsync()
    {
        await _vm.InitializeAsync();
        _vm.Email = Email;
        _accounts.PasswordResetRequestResults.Enqueue(Ok());
        await _vm.SendCodeCommand.ExecuteAsync();
        Assert.True(_vm.IsCodeStep);
    }

    // ---------- Parámetro de entrada ----------

    // ---------- Paso 1 ----------

    [Fact]
    public async Task SendCode_Success_GoesToCodeStepAndStartsCooldown()
    {
        _vm.Email = "  " + Email;
        _accounts.PasswordResetRequestResults.Enqueue(Ok());

        await _vm.SendCodeCommand.ExecuteAsync();

        Assert.Equal(new[] { Email }, _accounts.PasswordResetRequestCalls);
        Assert.True(_vm.IsCodeStep);
        Assert.Equal(Email, _vm.SentToEmail);
        Assert.Contains(PasswordResetViewModel.CodeSentMessage, _announcer.Messages);
        Assert.False(_vm.ResendCodeCommand.CanExecute(null));
        Assert.Equal("Reenviar código (60 s)", _vm.ResendText);
    }

    // ---------- Paso 2: validaciones ----------

    [Fact]
    public async Task ResetPassword_InvalidCodeAndShortPassword_MarksBothFieldsWithoutCallingService()
    {
        await GoToCodeStepAsync();
        _vm.Code = "12a";
        _vm.NewPassword = "corta";

        await _vm.ResetPasswordCommand.ExecuteAsync();

        Assert.Equal("El código tiene 6 números.", _vm.CodeError);
        Assert.Equal($"La contraseña debe tener al menos {AccountRules.PasswordMinLength} caracteres.", _vm.NewPasswordError);
        Assert.Equal(AccountViewModel.CheckFieldsMessage, _vm.ErrorMessage);
        Assert.Empty(_accounts.ResetPasswordCalls);
    }

    // ---------- Paso 2: resultados ----------

    [Fact]
    public async Task ResetPassword_Success_SendsNormalizedCodeAndGoesBackToAccountWithEmail()
    {
        await GoToCodeStepAsync();
        _vm.Code = " 123 456 ";
        _vm.NewPassword = NewPassword;
        _accounts.ResetPasswordResults.Enqueue(Ok());

        await _vm.ResetPasswordCommand.ExecuteAsync();

        Assert.Equal(new[] { (Email, "123456", NewPassword) }, _accounts.ResetPasswordCalls);
        var (route, parameters) = Assert.Single(_navigation.Navigations);
        Assert.Equal("..", route);
        Assert.Equal(Email, parameters![AccountViewModel.EmailParameter]);
        Assert.IsType<ShellNavigationQueryParameters>(parameters);
        Assert.IsType<PasswordChangedToken>(parameters[AccountViewModel.PasswordChangedParameter]);
        Assert.Equal(string.Empty, _vm.NewPassword);
        Assert.Equal(string.Empty, _vm.Code);
        Assert.Contains(AccountViewModel.PasswordChangedNotice, _announcer.Messages);
        Assert.False(_vm.HasError);
    }

    [Fact]
    public async Task ResetPassword_InvalidCode_ShowsMessageUnderCodeAndStaysOnPage()
    {
        await GoToCodeStepAsync();
        _vm.Code = "123456";
        _vm.NewPassword = NewPassword;
        _accounts.ResetPasswordResults.Enqueue(Failure(AccountResultStatus.InvalidCode));

        await _vm.ResetPasswordCommand.ExecuteAsync();

        Assert.Equal("El código no es correcto o ha caducado. Pide uno nuevo.", _vm.CodeError);
        Assert.True(_vm.HasCodeError);
        Assert.Null(_vm.ErrorMessage);
        Assert.Empty(_navigation.Navigations);
        Assert.True(_vm.IsCodeStep);
        Assert.Contains(PasswordResetViewModel.InvalidCodeMessage, _announcer.Messages);
    }

    // ---------- Reenviar código ----------

    [Fact]
    public async Task Resend_AfterCooldown_SendsToSameEmailAndRestartsWait()
    {
        await GoToCodeStepAsync();
        _vm.Code = "000000";
        for (var i = 0; i < 60; i++) _time.Advance(TimeSpan.FromSeconds(1));
        _accounts.PasswordResetRequestResults.Enqueue(Ok());

        await _vm.ResendCodeCommand.ExecuteAsync();

        Assert.Equal(new[] { Email, Email }, _accounts.PasswordResetRequestCalls);
        Assert.Equal(PasswordResetViewModel.CodeResentNotice, _vm.Notice);
        Assert.Equal("Reenviar código (60 s)", _vm.ResendText);
        Assert.False(_vm.ResendCodeCommand.CanExecute(null));
    }

    // ---------- Usar otro correo ----------

    // ---------- Espera recordada entre visitas ----------

    [Fact]
    public async Task SendCode_SameEmailAfterReopeningPage_KeepsRemainingWait()
    {
        var registry = new CodeResendRegistry();
        var first = new PasswordResetViewModel(_accounts, _navigation, _announcer, NullLogger<PasswordResetViewModel>.Instance, _time, registry);
        first.Email = Email;
        _accounts.PasswordResetRequestResults.Enqueue(Ok());
        await first.SendCodeCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        first.Suspend();

        var second = new PasswordResetViewModel(_accounts, _navigation, _announcer, NullLogger<PasswordResetViewModel>.Instance, _time, registry);
        await second.InitializeAsync();
        second.Email = "ANA@studyflow.test";
        _accounts.PasswordResetRequestResults.Enqueue(Ok());
        await second.SendCodeCommand.ExecuteAsync();

        Assert.True(second.IsCodeStep);
        Assert.Equal("Reenviar código (40 s)", second.ResendText);
        Assert.False(second.ResendCodeCommand.CanExecute(null));
    }

    // ---------- Ayuda por límite de envíos y fallos ----------

    [Fact]
    public async Task DeliveryHelp_ShownAfterInvalidCodeWithoutRevealingAccount()
    {
        await GoToCodeStepAsync();
        _vm.Code = "123456";
        _vm.NewPassword = NewPassword;
        _accounts.ResetPasswordResults.Enqueue(Failure(AccountResultStatus.InvalidCode));

        await _vm.ResetPasswordCommand.ExecuteAsync();

        Assert.True(_vm.ShowDeliveryHelp);
        Assert.Equal(PasswordResetViewModel.InvalidCodeMessage, _vm.CodeError);
        Assert.Null(_vm.ErrorMessage);
        Assert.DoesNotContain("cuenta", PasswordResetViewModel.DeliveryHelpMessage);
        Assert.Equal("Si no te llega el correo o el código no funciona, puede que se hayan pedido demasiados. Espera un rato y vuelve a intentarlo.",
            PasswordResetViewModel.DeliveryHelpMessage);
    }
}