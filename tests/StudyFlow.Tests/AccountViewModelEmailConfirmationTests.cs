using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>
/// «Cuenta»: tarjeta «Confirma tu correo» (visible según <see cref="AccountInfo.EmailConfirmed"/>, código, envío con
/// espera de 60 s) y el enlace con «Recuperar la contraseña» (ida con el email y vuelta con el aviso).
/// </summary>
public sealed class AccountViewModelEmailConfirmationTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly AccountViewModel _vm;

    public AccountViewModelEmailConfirmationTests()
    {
        _vm = new AccountViewModel(_accounts, _database.Db, new FakeDialogService(), _announcer, _navigation,
            NullLogger<AccountViewModel>.Instance, _time);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private static AccountInfo Ana(bool confirmed = false) => new(FakeApiHandler.AnaId, "ana@studyflow.test", "Ana", confirmed);

    private async Task SignInAsync(bool confirmed = false)
    {
        _accounts.Current = Ana(confirmed);
        await _vm.InitializeAsync();
    }

    // ---------- Visibilidad ----------

    // ---------- Confirmar ----------

    [Fact]
    public async Task Confirm_ValidCode_HidesCardAndShowsNotice()
    {
        await SignInAsync();
        _vm.EmailConfirmation.Code = " 123 456 ";
        _accounts.ConfirmEmailResults.Enqueue(AccountResult.Success(Ana(confirmed: true)));

        await _vm.ConfirmEmailCommand.ExecuteAsync();

        Assert.Equal(new[] { "123456" }, _accounts.ConfirmEmailCodes);
        Assert.False(_vm.ShowEmailConfirmation);
        Assert.Equal("Correo confirmado.", _vm.Notice);
        Assert.Contains(AccountViewModel.EmailConfirmedNotice, _announcer.Messages);
        Assert.Equal(string.Empty, _vm.EmailConfirmation.Code);
    }

    [Fact]
    public async Task Confirm_InvalidCode_ShowsMessageUnderCodeAndKeepsCard()
    {
        await SignInAsync();
        _vm.EmailConfirmation.Code = "123456";
        _accounts.ConfirmEmailResults.Enqueue(AccountResult.Failure(AccountResultStatus.InvalidCode));

        await _vm.ConfirmEmailCommand.ExecuteAsync();

        Assert.Equal("El código no es correcto o ha caducado. Pide uno nuevo.", _vm.EmailConfirmation.CodeError);
        Assert.True(_vm.ShowEmailConfirmation);
        Assert.False(_vm.HasNotice);
    }

    // ---------- Enviar código ----------

    [Fact]
    public async Task Send_Success_ShowsNoticeAndWaitsSixtySeconds()
    {
        await SignInAsync();
        _accounts.EmailConfirmationRequestResults.Enqueue(AccountResult.Success(Ana()));

        await _vm.SendConfirmationCodeCommand.ExecuteAsync();

        Assert.Equal(1, _accounts.EmailConfirmationRequestCalls);
        Assert.Equal(EmailConfirmationCard.CodeSentNotice, _vm.EmailConfirmation.Notice);
        Assert.Equal("Enviar código (60 s)", _vm.EmailConfirmation.SendText);
        Assert.False(_vm.SendConfirmationCodeCommand.CanExecute(null));
        Assert.True(_vm.ConfirmEmailCommand.CanExecute(null));

        for (var i = 0; i < 59; i++) _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Enviar código (1 s)", _vm.EmailConfirmation.SendText);
        Assert.False(_vm.SendConfirmationCodeCommand.CanExecute(null));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Enviar código", _vm.EmailConfirmation.SendText);
        Assert.True(_vm.SendConfirmationCodeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Logout_ClearsCodeAndWait()
    {
        await SignInAsync();
        _accounts.EmailConfirmationRequestResults.Enqueue(AccountResult.Success(Ana()));
        await _vm.SendConfirmationCodeCommand.ExecuteAsync();
        _vm.EmailConfirmation.Code = "123";

        await _vm.LogoutCommand.ExecuteAsync();

        Assert.Equal(string.Empty, _vm.EmailConfirmation.Code);
        Assert.False(_vm.EmailConfirmation.HasNotice);
        Assert.Equal("Enviar código", _vm.EmailConfirmation.SendText);
    }

    // ---------- Recuperar la contraseña ----------

    [Fact]
    public async Task ForgotPassword_PassesTypedEmail()
    {
        await _vm.InitializeAsync();
        _vm.ShowLoginCommand.Execute(null);
        _vm.Email = "  ana@studyflow.test ";

        await _vm.ForgotPasswordCommand.ExecuteAsync();

        var (route, parameters) = Assert.Single(_navigation.Navigations);
        Assert.Equal(PasswordResetViewModel.Route, route);
        Assert.Equal("ana@studyflow.test", parameters![PasswordResetViewModel.EmailParameter]);
    }

    [Fact]
    public async Task ApplyQueryAttributes_PasswordChanged_ShowsLoginWithEmailAndNotice()
    {
        await _vm.InitializeAsync();
        Assert.True(_vm.IsRegisterMode);

        _vm.ApplyQueryAttributes(AccountViewModel.BuildPasswordChangedParameters("ana@studyflow.test"));
        await _vm.InitializeAsync();

        Assert.True(_vm.IsLoginMode);
        Assert.True(_vm.ShowForm);
        Assert.Equal("ana@studyflow.test", _vm.Email);
        Assert.Equal(string.Empty, _vm.Password);
        Assert.Equal("Contraseña cambiada. Entra con la nueva contraseña.", _vm.Notice);
    }

    // ---------- Vuelta desde «Recuperar la contraseña»: un solo uso ----------

    [Fact]
    public async Task ApplyQueryAttributes_SameParametersAgain_DoesNotShowNoticeOrOverwriteEmail()
    {
        await _vm.InitializeAsync();
        var parameters = AccountViewModel.BuildPasswordChangedParameters("ana@studyflow.test");
        _vm.ApplyQueryAttributes(parameters);
        _vm.ShowRegisterCommand.Execute(null);
        _vm.Email = "nueva@studyflow.test";

        _vm.ApplyQueryAttributes(parameters);

        Assert.False(_vm.HasNotice);
        Assert.Equal("nueva@studyflow.test", _vm.Email);
        Assert.True(_vm.IsRegisterMode);
    }

    // ---------- Espera alineada con el servidor ----------

    [Fact]
    public async Task Send_ThenReopenPage_KeepsWaitForSameAccount()
    {
        var registry = new CodeResendRegistry();
        var first = new AccountViewModel(_accounts, _database.Db, new FakeDialogService(), _announcer, _navigation,
            NullLogger<AccountViewModel>.Instance, _time, registry);
        _accounts.Current = Ana();
        await first.InitializeAsync();
        _accounts.EmailConfirmationRequestResults.Enqueue(AccountResult.Success(Ana()));
        await first.SendConfirmationCodeCommand.ExecuteAsync();
        _time.Advance(TimeSpan.FromSeconds(15));
        first.Suspend();

        var second = new AccountViewModel(_accounts, _database.Db, new FakeDialogService(), _announcer, _navigation,
            NullLogger<AccountViewModel>.Instance, _time, registry);
        await second.InitializeAsync();

        Assert.Equal("Enviar código (45 s)", second.EmailConfirmation.SendText);
        Assert.False(second.SendConfirmationCodeCommand.CanExecute(null));
    }
}