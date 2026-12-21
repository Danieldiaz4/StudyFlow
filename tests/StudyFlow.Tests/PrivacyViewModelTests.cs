using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla de privacidad: carga, interruptor, desbloqueo, eliminación de cuenta y cambios de cuenta.</summary>
public sealed class PrivacyViewModelTests
{
    private const string Password = "Clave-Secreta-2026";
    private static readonly Guid Ana = FriendsVmData.AnaId;
    private static readonly Guid Bea = FriendsVmData.BeaId;
    private static readonly Guid Carla = FriendsVmData.CarlaId;
    private static readonly DateTimeOffset Nov10 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private readonly FriendsClock _clock = new(FriendsVmData.Now);
    private readonly FakeFriendsService _friends = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeApiCallerForViewModel _account = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly PrivacyViewModel _vm;

    public PrivacyViewModelTests()
    {
        _account.CurrentAccountId = Ana;
        _vm = Create(_navigation);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PrivacyViewModel Create(INavigationService navigation) =>
        new(_friends, _accounts, _account, _dialogs, navigation, _announcer, NullLogger<PrivacyViewModel>.Instance, _clock);

    private static BlockedAccountItem Blocked(Guid id, string name, DateTimeOffset? at = null) => new(id, name, at ?? Nov10);

    private static FriendsResult<PrivacySettings> PrivacyOk(bool accepts) => FriendsVmData.Ok(new PrivacySettings(accepts));

    private static FriendsResult<PrivacySettings> PrivacyFail(FriendsResultStatus status, bool? lastKnown = null) =>
        FriendsVmData.Fail(status, lastKnown is { } known ? new PrivacySettings(known) : null);

    private static FriendsResult<IReadOnlyList<BlockedAccountItem>> BlockedOk(params BlockedAccountItem[] items) =>
        FriendsVmData.Ok<IReadOnlyList<BlockedAccountItem>>(items);

    private static AccountResult Deleted() => new() { Status = AccountResultStatus.Success };

    /// <summary>Prepara la respuesta correcta de ajuste y lista y abre la pantalla.</summary>
    private Task LoadAsync(bool accepts = true, params BlockedAccountItem[] blocked)
    {
        _friends.PrivacyResults.Enqueue(PrivacyOk(accepts));
        _friends.BlockedListResults.Enqueue(BlockedOk(blocked));
        return _vm.InitializeAsync();
    }

    // ---------- Carga ----------

    [Fact]
    public async Task InitializeAsync_SignedIn_LoadsSettingAndBlockedList()
    {
        await LoadAsync(false, Blocked(Bea, "Bea"));

        Assert.True(_vm.ShowContent);
        Assert.True(_vm.HasPrivacy);
        Assert.False(_vm.AcceptsFriendRequests);
        Assert.False(_vm.ShowPrivacyUnknown);
        Assert.False(_vm.ShowBlockedUnknown);
        Assert.Equal(Bea, Assert.Single(_vm.Blocked).AccountId);
        Assert.False(_vm.IsEmpty);
        Assert.False(_vm.HasStaleNotice);
        Assert.Empty(_announcer.Messages);
    }

    // ---------- Interruptor de solicitudes ----------

    [Fact]
    public async Task AcceptsFriendRequests_Closed_SavesAndShowsClosedNotice()
    {
        await LoadAsync(true);
        _friends.SetPrivacyResults.Enqueue(PrivacyOk(false));

        _vm.AcceptsFriendRequests = false;
        await _vm.WhenToggleHandledAsync();

        Assert.Equal(new[] { false }, _friends.SetPrivacyCalls);
        Assert.False(_vm.AcceptsFriendRequests);
        Assert.Equal(PrivacyViewModel.RequestsClosedNotice, _vm.PrivacyNotice);
        Assert.True(_vm.HasPrivacyNotice);
        Assert.Equal("Nadie puede usar tu código para enviarte solicitudes. El código no se borra.", _vm.AcceptsFriendRequestsDetail);
        Assert.Contains(PrivacyViewModel.RequestsClosedNotice, _announcer.Messages);
    }

    [Fact]
    public async Task AcceptsFriendRequests_ServerFails_RevertsToConfirmedValueAndShowsError()
    {
        await LoadAsync(true);
        _friends.SetPrivacyResults.Enqueue(PrivacyFail(FriendsResultStatus.ServerUnavailable));

        _vm.AcceptsFriendRequests = false;
        await _vm.WhenToggleHandledAsync();

        Assert.True(_vm.AcceptsFriendRequests);
        Assert.Equal(FriendsViewModel.ServerUnavailableMessage, _vm.PrivacyError);
        Assert.True(_vm.HasPrivacyError);
        Assert.Null(_vm.PrivacyNotice);
        Assert.Contains(FriendsViewModel.ServerUnavailableMessage, _announcer.Messages);
    }

    // ---------- Desbloquear ----------

    [Fact]
    public async Task UnblockCommand_Confirmed_RemovesEntryAndAnnounces()
    {
        await LoadAsync(true, Blocked(Bea, "Bea"), Blocked(Carla, "Carla"));
        _friends.UnblockResults.Enqueue(FriendsResult.Ok());
        var entry = _vm.Blocked[0];

        await _vm.UnblockCommand.ExecuteAsync(entry);

        var confirmation = Assert.Single(_dialogs.Confirmations);
        Assert.Equal(PrivacyViewModel.UnblockTitle, confirmation.Title);
        Assert.Equal(PrivacyViewModel.BuildUnblockMessage(entry), confirmation.Message);
        Assert.Equal(PrivacyViewModel.UnblockAccept, confirmation.Accept);
        Assert.Equal(new[] { Bea }, _friends.Unblocks);
        Assert.Equal(new[] { Carla }, _vm.Blocked.Select(b => b.AccountId).ToArray());
        Assert.Contains("Has desbloqueado a Bea.", _announcer.Messages);
        Assert.Contains("Desbloquear no recupera la amistad", confirmation.Message);
    }

    [Fact]
    public async Task UnblockCommand_AccountChangedWhileConfirming_DoesNotUnblockAndReloadsNewAccount()
    {
        await LoadAsync(true, Blocked(Bea, "Bea"));
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = gate;
        _friends.PrivacyResults.Enqueue(PrivacyOk(false));
        _friends.BlockedListResults.Enqueue(BlockedOk(Blocked(Carla, "Carla")));

        var unblock = _vm.UnblockCommand.ExecuteAsync(_vm.Blocked[0]);
        await _dialogs.ConfirmStarted.Task.WaitAsync(SafetyNet.Limit, Ct);
        _account.SwitchTo(Carla);
        gate.SetResult(true);
        await unblock;

        Assert.Empty(_friends.Unblocks);
        Assert.Equal(2, _friends.PrivacyCalls);
        Assert.Equal(new[] { Carla }, _vm.Blocked.Select(b => b.AccountId).ToArray());
        Assert.False(_vm.AcceptsFriendRequests);
    }

    // ---------- Eliminar cuenta ----------

    [Fact]
    public async Task DeleteAccount_EmptyPassword_ShowsPasswordErrorWithoutAskingOrCalling()
    {
        await LoadAsync(true);
        _vm.DeletePassword = "";

        await _vm.DeleteAccountCommand.ExecuteAsync();

        Assert.Equal(PrivacyViewModel.PasswordRequiredMessage, _vm.DeletePasswordError);
        Assert.True(_vm.HasDeletePasswordError);
        Assert.Empty(_dialogs.Confirmations);
        Assert.Empty(_accounts.DeletePasswords);
        Assert.Contains(PrivacyViewModel.PasswordRequiredMessage, _announcer.Messages);
    }

    [Fact]
    public async Task DeleteAccount_Success_ShowsDeletedAlertClearsDataAndGoesBack()
    {
        await LoadAsync(true, Blocked(Bea, "Bea"));
        _vm.DeletePassword = Password;
        _vm.ConfirmIrreversible = true;
        // Como el servicio real: la sesión se cierra (y se avisa) antes de devolver el resultado.
        _accounts.OnDelete = () => _account.SwitchTo(null);
        _accounts.DeleteResults.Enqueue(Deleted());

        await _vm.DeleteAccountCommand.ExecuteAsync();

        Assert.Equal(new[] { Password }, _accounts.DeletePasswords);
        Assert.Equal(PrivacyViewModel.DeletedTitle, Assert.Single(_dialogs.Alerts).Title);
        Assert.Equal(PrivacyViewModel.DeletedMessage, Assert.Single(_dialogs.Alerts).Message);
        Assert.Equal("..", Assert.Single(_navigation.Navigations).Route);
        Assert.Contains(PrivacyViewModel.DeletedTitle, _announcer.Messages);
        Assert.False(_vm.RequiresSignIn);
        Assert.False(_vm.HasPrivacy);
        Assert.Empty(_vm.Blocked);
        Assert.Equal(string.Empty, _vm.DeletePassword);
        Assert.False(_vm.ConfirmIrreversible);
        Assert.False(_vm.IsBusy);
    }

    [Fact]
    public async Task DeleteAccount_SuspendedDuringConfirmation_DoesNotDelete()
    {
        await LoadAsync(true);
        _vm.DeletePassword = Password;
        _vm.ConfirmIrreversible = true;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogs.ConfirmGate = gate;

        var delete = _vm.DeleteAccountCommand.ExecuteAsync();
        await _dialogs.ConfirmStarted.Task.WaitAsync(SafetyNet.Limit, Ct);
        _vm.Suspend();
        gate.SetResult(true);
        await delete;

        Assert.Empty(_accounts.DeletePasswords);
        Assert.Equal(string.Empty, _vm.DeletePassword);
        Assert.Empty(_navigation.Navigations);
    }

    // ---------- Ciclo de vida y cambios de cuenta ----------

    [Fact]
    public async Task AccountChanged_WhileVisibleToAnotherAccount_ReloadsNewAccount()
    {
        await LoadAsync(true, Blocked(Bea, "Bea"));
        _friends.PrivacyResults.Enqueue(PrivacyOk(false));
        _friends.BlockedListResults.Enqueue(BlockedOk(Blocked(Carla, "Carla")));

        _account.SwitchTo(Carla);
        await _vm.WhenAccountChangeHandledAsync();

        Assert.Equal(2, _friends.PrivacyCalls);
        Assert.False(_vm.AcceptsFriendRequests);
        Assert.Equal(new[] { Carla }, _vm.Blocked.Select(b => b.AccountId).ToArray());
        Assert.False(_vm.RequiresSignIn);
    }

    [Fact]
    public async Task Suspend_ClearsDeletePasswordAndNotice()
    {
        await LoadAsync(true);
        _vm.DeletePassword = Password;
        _friends.SetPrivacyResults.Enqueue(PrivacyOk(false));
        _vm.AcceptsFriendRequests = false;
        await _vm.WhenToggleHandledAsync();
        Assert.NotNull(_vm.PrivacyNotice);

        _vm.Suspend();

        Assert.Equal(string.Empty, _vm.DeletePassword);
        Assert.Null(_vm.PrivacyNotice);
        Assert.Equal(0, _account.SubscriberCount);
    }
}
