using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Mensaje de sesión cuando el cambio de cuenta y la respuesta «sesión caducada» llegan en cualquier orden.</summary>
public sealed class FriendsViewModelSessionMessageTests
{
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task LoadWithDataAsync() =>
        _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)]), FriendsVmData.Active("ABCDEFGH"));

    /// <summary>Ningún dato de la cuenta anterior sigue en pantalla.</summary>
    private void AssertNoPreviousAccountData()
    {
        Assert.Empty(Vm.Groups);
        Assert.Null(Vm.Invitation);
        Assert.False(Vm.HasInvitationCode);
        Assert.Equal(string.Empty, Vm.InvitationCode);
        Assert.Equal(string.Empty, Vm.FriendCode);
    }

    [Fact]
    public async Task SessionExpired_EventBeforeResult_ShowsSessionExpiredMessage()
    {
        await LoadWithDataAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Friends.OnSummaryCall = _ => entered.TrySetResult();
        _h.Friends.SummaryGate = gate;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Fail<FriendsSummary>(FriendsResultStatus.SessionExpired));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Fail<InvitationState>(FriendsResultStatus.SessionExpired));

        var refresh = Vm.RefreshCommand.ExecuteAsync();
        await entered.Task.WaitAsync(SafetyNet.Limit, Ct);

        // El cierre llega antes que la respuesta fallida.
        _h.Account.SwitchTo(null);
        await Task.Yield();
        await Vm.WhenAccountChangeHandledAsync();
        gate.SetResult();
        await refresh;

        Assert.True(Vm.RequiresSignIn);
        Assert.Equal(FriendsViewModel.SessionExpiredMessage, Vm.SignInMessage);
        Assert.False(Vm.ShowContent);
        AssertNoPreviousAccountData();
    }

    [Fact]
    public async Task SessionExpired_ResultBeforeEvent_KeepsSessionExpiredMessage()
    {
        await LoadWithDataAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Friends.OnSummaryCall = _ => entered.TrySetResult();
        _h.Friends.SummaryGate = gate;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Fail<FriendsSummary>(FriendsResultStatus.SessionExpired));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Fail<InvitationState>(FriendsResultStatus.SessionExpired));

        var refresh = Vm.RefreshCommand.ExecuteAsync();
        await entered.Task.WaitAsync(SafetyNet.Limit, Ct);

        // La respuesta «caducada» llega antes que el evento de cambio.
        gate.SetResult();
        await refresh;
        Assert.Equal(FriendsViewModel.SessionExpiredMessage, Vm.SignInMessage);

        _h.Account.SwitchTo(null);
        await Task.Yield();
        await Vm.WhenAccountChangeHandledAsync();

        Assert.True(Vm.RequiresSignIn);
        Assert.Equal(FriendsViewModel.SessionExpiredMessage, Vm.SignInMessage);
        AssertNoPreviousAccountData();
    }
}
