using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class AccountViewModelTests : IAsyncDisposable
{
    private const string Password = "Clave-Secreta-2026";
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid AnaId = FakeApiHandler.AnaId;
    private readonly TestDatabase _database = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly AccountViewModel _viewModel;

    public AccountViewModelTests()
    {
        _viewModel = new AccountViewModel(_accounts, _database.Db, _dialogs, _announcer, new FakeNavigationService(),
            NullLogger<AccountViewModel>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private static AccountInfo Ana() => new(AnaId, "ana@studyflow.test", "Ana");

    private static AccountResult Success(AccountInfo? account = null) => AccountResult.Success(account ?? Ana());

    private static PendingAccountSwitch Pending(Guid accountId, string email, string name) =>
        new(new AuthResponse(accountId, email, name, "access-1", Now.AddMinutes(15), "refresh-1"), Now.AddMinutes(5));

    private void FillRegister(string email = "ana@studyflow.test", string password = Password, string name = "Ana")
    {
        _viewModel.Email = email;
        _viewModel.Password = password;
        _viewModel.DisplayName = name;
    }

    private void FillLogin(string email = "ana@studyflow.test", string password = Password)
    {
        _viewModel.Email = email;
        _viewModel.Password = password;
    }

    private void AssertNoDialogContains(string text)
    {
        foreach (var (title, message, _) in _dialogs.Confirmations)
        {
            Assert.DoesNotContain(text, title);
            Assert.DoesNotContain(text, message);
        }
        foreach (var (title, message) in _dialogs.Alerts)
        {
            Assert.DoesNotContain(text, title);
            Assert.DoesNotContain(text, message);
        }
        Assert.DoesNotContain(text, _viewModel.ErrorMessage ?? string.Empty);
    }

    // ---------- Estado inicial ----------

    [Fact]
    public async Task InitializeAsync_NoAccount_ShowsFormAndPrefillsDisplayNameWithAlias()
    {
        await _database.Db.SaveLocalProfileAsync(new LocalProfile { Alias = "Ana" });

        await _viewModel.InitializeAsync();

        Assert.True(_viewModel.ShowForm);
        Assert.False(_viewModel.IsSignedIn);
        Assert.True(_viewModel.IsRegisterMode);
        Assert.Equal("Ana", _viewModel.DisplayName);
        Assert.False(_viewModel.HasError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenAsync_FromTogetherWelcome_OpensRequestedForm(bool signIn)
    {
        var navigation = new FakeNavigationService();
        await AccountViewModel.OpenAsync(navigation, signIn);
        var (route, parameters) = Assert.Single(navigation.Navigations);

        if (parameters is not null) _viewModel.ApplyQueryAttributes(parameters);
        await _viewModel.InitializeAsync();

        Assert.Equal(AccountViewModel.Route, route);
        Assert.True(_viewModel.ShowForm);
        Assert.Equal(signIn, _viewModel.IsLoginMode);
    }

    [Fact]
    public async Task InitializeAsync_ReadFails_ShowsErrorAndRetryThenRecovers()
    {
        _accounts.GetCurrentError = new InvalidOperationException("almacén bloqueado");

        await _viewModel.InitializeAsync();

        Assert.Equal(AccountViewModel.LoadErrorMessage, _viewModel.ErrorMessage);
        Assert.True(_viewModel.ShowRetry);
        Assert.False(_viewModel.ShowForm);

        _accounts.GetCurrentError = null;
        await _viewModel.RetryCommand.ExecuteAsync();

        Assert.False(_viewModel.HasError);
        Assert.False(_viewModel.ShowRetry);
        Assert.True(_viewModel.ShowForm);
    }

    // ---------- Validación ----------

    [Fact]
    public async Task SubmitRegister_InvalidFields_MarksEachFieldWithoutCallingService()
    {
        await _viewModel.InitializeAsync();
        FillRegister(email: "mal", password: "corta", name: "");

        await _viewModel.SubmitCommand.ExecuteAsync();

        Assert.True(_viewModel.HasEmailError);
        Assert.True(_viewModel.HasPasswordError);
        Assert.True(_viewModel.HasDisplayNameError);
        Assert.Equal(AccountViewModel.CheckFieldsMessage, _viewModel.ErrorMessage);
        Assert.Empty(_accounts.RegisterCalls);
        Assert.Empty(_accounts.LoginCalls);
    }

    // ---------- Alta y acceso ----------

    [Fact]
    public async Task SubmitLogin_Success_ClearsPasswordShowsSessionAndAnnounces()
    {
        await _viewModel.InitializeAsync();
        _viewModel.ShowLoginCommand.Execute(null);
        FillLogin();
        _accounts.LoginResults.Enqueue(Success());

        await _viewModel.SubmitCommand.ExecuteAsync();

        Assert.Equal(string.Empty, _viewModel.Password);
        Assert.True(_viewModel.IsSignedIn);
        Assert.Equal("Has entrado como Ana.", Assert.Single(_announcer.Messages));
    }

    // ---------- Cambio de cuenta ----------

    [Fact]
    public async Task SubmitLogin_OtherAccountConfirmed_CallsConfirmAndShowsSession()
    {
        await _viewModel.InitializeAsync();
        _viewModel.ShowLoginCommand.Execute(null);
        FillLogin();
        var pending = Pending(AnaId, "ana@studyflow.test", "Ana");
        _accounts.LoginResults.Enqueue(new AccountResult { Status = AccountResultStatus.AccountSwitchRequired, PendingSwitch = pending });
        _accounts.ConfirmResults.Enqueue(Success());
        _dialogs.ConfirmResult = true;

        await _viewModel.SubmitCommand.ExecuteAsync();

        Assert.Same(pending, Assert.Single(_accounts.Confirmed));
        Assert.Empty(_accounts.Cancelled);
        Assert.Equal(AccountViewModel.LoginSwitchTitle, _dialogs.Confirmations[0].Title);
        Assert.Contains("Ana (ana@studyflow.test)", _dialogs.Confirmations[0].Message);
        Assert.True(_viewModel.IsSignedIn);
        AssertNoDialogContains(Password);
    }

    [Fact]
    public async Task SubmitLogin_OtherAccountRejected_CancelsPendingAndShowsMessage()
    {
        await _viewModel.InitializeAsync();
        _viewModel.ShowLoginCommand.Execute(null);
        FillLogin();
        var pending = Pending(AnaId, "ana@studyflow.test", "Ana");
        _accounts.LoginResults.Enqueue(new AccountResult { Status = AccountResultStatus.AccountSwitchRequired, PendingSwitch = pending });
        _dialogs.ConfirmResult = false;

        await _viewModel.SubmitCommand.ExecuteAsync();

        Assert.Same(pending, Assert.Single(_accounts.Cancelled));
        Assert.Empty(_accounts.Confirmed);
        Assert.Equal(AccountViewModel.SwitchCancelledMessage, _viewModel.ErrorMessage);
        Assert.False(_viewModel.IsSignedIn);
    }

    // ---------- Mensajes ----------

    [Theory]
    [InlineData(1000, "Demasiados intentos. Espera 1 segundo y vuelve a probar.")]
    [InlineData(60000, "Demasiados intentos. Espera 1 minuto y vuelve a probar.")]
    [InlineData(61000, "Demasiados intentos. Espera 2 minutos y vuelve a probar.")]
    public void DescribeTooManyRequests_RetryAfter_RoundsUpToSecondsOrMinutes(int milliseconds, string expected) =>
        Assert.Equal(expected, AccountViewModel.DescribeTooManyRequests(TimeSpan.FromMilliseconds(milliseconds)));

    // ---------- Doble ejecución, suspensión y cierre de sesión ----------

    [Fact]
    public async Task Suspend_DuringOperation_DoesNotApplyResultAndClearsPassword()
    {
        await _viewModel.InitializeAsync();
        FillRegister();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _accounts.OperationGate = gate;
        _accounts.RegisterResults.Enqueue(Success());

        var submit = _viewModel.SubmitCommand.ExecuteAsync();
        await _accounts.OperationStarted.Task.WaitAsync(SafetyNet.Limit);
        _viewModel.Suspend();
        gate.SetResult();
        await submit.WaitAsync(SafetyNet.Limit);

        Assert.Null(_viewModel.Account);
        Assert.False(_viewModel.IsSignedIn);
        Assert.Equal(string.Empty, _viewModel.Password);
        Assert.Empty(_announcer.Messages);
        Assert.False(_viewModel.HasError);
        Assert.False(_viewModel.IsBusy);
        // Carga inicial + relectura al terminar la operación cancelada.
        Assert.Equal(2, _accounts.GetCurrentCalls);
    }

    [Fact]
    public async Task Logout_Confirmed_ClearsSessionKeepsEmailAndAnnounces()
    {
        _accounts.Current = Ana();
        await _viewModel.InitializeAsync();
        _dialogs.ConfirmResult = true;

        await _viewModel.LogoutCommand.ExecuteAsync();

        Assert.Equal(1, _accounts.LogoutCalls);
        Assert.False(_viewModel.IsSignedIn);
        Assert.True(_viewModel.ShowForm);
        Assert.Equal("ana@studyflow.test", _viewModel.Email);
        Assert.Equal(string.Empty, _viewModel.Password);
        Assert.False(_viewModel.IsRegisterMode);
        Assert.Equal(AccountViewModel.LogoutTitle, _dialogs.Confirmations[0].Title);
        Assert.Equal(AccountViewModel.LoggedOutAnnouncement, Assert.Single(_announcer.Messages));
    }

    // ---------- Relectura del estado real ----------

    [Fact]
    public async Task Suspend_WhileSwitchConfirmationOpen_CancelsPendingSwitch()
    {
        await _viewModel.InitializeAsync();
        _viewModel.ShowLoginCommand.Execute(null);
        FillLogin();
        var pending = Pending(AnaId, "ana@studyflow.test", "Ana");
        _accounts.LoginResults.Enqueue(new AccountResult { Status = AccountResultStatus.AccountSwitchRequired, PendingSwitch = pending });
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = confirmation;

        var submit = _viewModel.SubmitCommand.ExecuteAsync();
        await _dialogs.ConfirmStarted.Task.WaitAsync(SafetyNet.Limit);
        // La página se suspende con el diálogo abierto: el acceso pendiente no puede confirmarse.
        _viewModel.Suspend();
        confirmation.SetResult(true);
        await submit.WaitAsync(SafetyNet.Limit);

        Assert.Same(pending, Assert.Single(_accounts.Cancelled));
        Assert.Empty(_accounts.Confirmed);
        Assert.False(_viewModel.IsSignedIn);
        Assert.False(_viewModel.HasError);
        Assert.Empty(_announcer.Messages);
        Assert.False(_viewModel.IsBusy);
    }

    // ---------- Descripción de la operación en curso ----------
}
