using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Cambios de cuenta y ciclo de vida: nunca se muestran datos de la cuenta anterior.</summary>
public sealed class FriendsViewModelAccountTests
{
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private Task LoadAnaAsync() =>
        _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")]), FriendsVmData.Active("AAAAAAAA"));

    // ===================== Cambio con la pantalla visible =====================

    [Fact]
    public async Task AccountSignedOut_WhileVisible_ClearsDataShowsMessageAndDoesNotReload()
    {
        await LoadAnaAsync();
        var summaryCalls = _h.Friends.SummaryCalls.Count;
        var invitationCalls = _h.Friends.InvitationCalls;

        _h.Account.SwitchTo(null);
        await Task.Yield();
        await Vm.WhenAccountChangeHandledAsync();

        Assert.Empty(Vm.Groups);
        Assert.Null(Vm.Invitation);
        Assert.Equal(FriendsViewModel.SignedOutMessage, Vm.SignInMessage);
        Assert.True(Vm.RequiresSignIn);
        Assert.False(Vm.ShowContent);
        Assert.Equal(summaryCalls, _h.Friends.SummaryCalls.Count);
        Assert.Equal(invitationCalls, _h.Friends.InvitationCalls);
    }

    [Fact]
    public async Task AccountSwitched_WhileVisible_ClearsOldAccountAndReloadsNewOne()
    {
        await LoadAnaAsync();
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        _h.Account.SwitchTo(FriendsVmData.CarlaId);
        await Task.Yield();
        await Vm.WhenAccountChangeHandledAsync();

        Assert.Equal(new[] { "Carla" }, _h.Names());
        Assert.False(Vm.IsInvitationActive);
        Assert.Equal(FriendsVmData.CarlaId, _h.Account.CurrentAccountId);
        Assert.False(Vm.RequiresSignIn);
        Assert.False(Vm.HasError);
    }

    [Fact]
    public async Task AccountSwitched_DuringOperation_OldResultIsDiscarded()
    {
        await LoadAnaAsync();
        // La respuesta de Ana que llega tarde: no debe aparecer nunca.
        var gate = new TaskCompletionSource();
        _h.Friends.SummaryGate = gate;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Luis")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Active("BBBBBBBB")));
        // Recarga para Carla, que sí debe mostrarse.
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Dani")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        var refresh = Vm.RefreshCommand.ExecuteAsync();
        _h.Account.SwitchTo(FriendsVmData.CarlaId);
        Assert.Empty(Vm.Groups);
        Assert.Null(Vm.Invitation);

        gate.SetResult();
        await refresh;
        await Vm.WhenAccountChangeHandledAsync();

        var names = _h.Names();
        Assert.Equal(new[] { "Dani" }, names);
        Assert.DoesNotContain("Luis", names);
        Assert.DoesNotContain("Beatriz", names);
        Assert.False(Vm.IsInvitationActive);
        Assert.Equal(string.Empty, Vm.InvitationCode);
        Assert.False(Vm.IsBusy);
    }

    // ===================== Página no visible =====================

    [Fact]
    public async Task InitializeAsync_AccountChangedWhileHidden_ClearsBeforeLoading()
    {
        await LoadAnaAsync();
        Vm.Suspend();
        // Cambio de cuenta sin que la pantalla lo vea (ya no está suscrita).
        _h.Account.CurrentAccountId = FriendsVmData.CarlaId;
        int? groupsWhenLoading = null;
        _h.Friends.OnSummaryCall = _ =>
        {
            groupsWhenLoading ??= Vm.Groups.Count;
        };
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await Vm.InitializeAsync();

        Assert.Equal(0, groupsWhenLoading ?? -1);
        Assert.Equal(new[] { "Carla" }, _h.Names());
        Assert.Equal(1, _h.Account.SubscriberCount);
    }
}
