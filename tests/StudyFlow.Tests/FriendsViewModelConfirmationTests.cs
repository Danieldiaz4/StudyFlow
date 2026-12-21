using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Operaciones con confirmación ya en marcha: el diálogo abierto ocupa la pantalla y el resultado se decide al final.</summary>
public sealed class FriendsViewModelConfirmationTests
{
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task LoadWithCodeAsync() =>
        _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)]), FriendsVmData.Active("ABCDEFGH"));

    private Task WaitForDialogAsync() => _h.Dialogs.ConfirmStarted.Task.WaitAsync(SafetyNet.Limit, Ct);

    [Fact]
    public async Task Revoke_InitializeDuringDialog_ActionRunsThenReloads()
    {
        await LoadWithCodeAsync();
        var revokeCallsSeenByReload = new List<int>();
        _h.Friends.OnSummaryCall = _ => revokeCallsSeenByReload.Add(_h.Friends.RevokeCalls);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Dialogs.ConfirmGate = gate;
        _h.Friends.RevokeResults.Enqueue(FriendsResult.Ok());

        var revoke = Vm.RevokeInvitationCommand.ExecuteAsync();
        await WaitForDialogAsync();

        // Volver a la pantalla con el diálogo abierto no inicia una carga: queda para cuando acabe la operación.
        await Vm.InitializeAsync();
        Assert.Equal(new[] { false }, _h.Friends.SummaryCalls);

        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
        gate.SetResult(true);
        await revoke;

        Assert.Equal(1, _h.Friends.RevokeCalls);
        Assert.Equal(new[] { 1 }, revokeCallsSeenByReload);
        Assert.Equal(new[] { false, false }, _h.Friends.SummaryCalls);
        Assert.False(Vm.IsInvitationActive);
    }

    [Fact]
    public async Task Remove_SuspendDuringDialog_DoesNotCallService()
    {
        await LoadWithCodeAsync();
        var entry = Vm.Groups.Single(g => g.Kind == FriendEntryKind.Friend).Single();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Dialogs.ConfirmGate = gate;

        var remove = Vm.RemoveFriendCommand.ExecuteAsync(entry);
        await WaitForDialogAsync();

        Vm.Suspend();
        gate.SetResult(true);
        await remove;

        Assert.Empty(_h.Friends.Removed);
        Assert.False(Vm.IsBusy);
    }

    [Fact]
    public async Task Create_AccountChangedDuringDialog_DoesNotCreateAndReloads()
    {
        await LoadWithCodeAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Dialogs.ConfirmGate = gate;

        // Hay código activo: crear otro pide confirmación.
        var create = Vm.CreateInvitationCommand.ExecuteAsync();
        await WaitForDialogAsync();

        _h.Account.SwitchTo(FriendsVmData.CarlaId);
        await Task.Yield();
        await Vm.WhenAccountChangeHandledAsync();

        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla", FriendsVmData.CarlaId)])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
        gate.SetResult(true);
        await create;

        Assert.Equal(0, _h.Friends.CreateCalls);
        Assert.Equal(new[] { "Carla" }, _h.Names());
        Assert.False(Vm.HasInvitationCode);
        Assert.False(Vm.IsBusy);
        Assert.Equal(2, _h.Friends.SummaryCalls.Count);
    }
}
