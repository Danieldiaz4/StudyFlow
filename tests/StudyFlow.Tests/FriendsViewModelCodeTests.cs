using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Código de invitación propio: estados, formato, crear, revocar, copiar y compartir.</summary>
public sealed class FriendsViewModelCodeTests
{
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private Task LoadWithInvitationAsync(InvitationState invitation) =>
        _h.LoadAsync(FriendsVmData.Summary(), invitation);

    // ===================== Estados =====================

    [Fact]
    public async Task ActiveWithCode_ShowsCodeAndHidesOtherStates()
    {
        await LoadWithInvitationAsync(FriendsVmData.Active("ABCDEFGH"));

        Assert.True(Vm.IsInvitationActive);
        Assert.True(Vm.HasInvitationCode);
        Assert.False(Vm.ShowActiveWithoutCode);
        Assert.False(Vm.ShowNoInvitation);
        Assert.False(Vm.ShowInvitationUnknown);
        Assert.True(Vm.CopyCodeCommand.CanExecute(null));
        Assert.True(Vm.ShareCodeCommand.CanExecute(null));
        Assert.True(Vm.RevokeInvitationCommand.CanExecute(null));
    }

    [Fact]
    public async Task Expired_ByClockIsNotActive()
    {
        await LoadWithInvitationAsync(FriendsVmData.Active("ABCDEFGH", FriendsVmData.Now.AddHours(1)));
        Assert.True(Vm.IsInvitationActive);

        _h.Clock.Advance(TimeSpan.FromHours(2));

        Assert.False(Vm.IsInvitationActive);
        Assert.False(Vm.HasInvitationCode);
        Assert.True(Vm.ShowNoInvitation);
        Assert.Equal(string.Empty, Vm.InvitationExpiry);
    }

    // ===================== Formato =====================

    // ===================== Crear =====================

    [Fact]
    public async Task CreateInvitation_WithActiveCode_AsksConfirmationAndRegenerates()
    {
        await LoadWithInvitationAsync(FriendsVmData.Active("ABCDEFGH"));
        _h.Dialogs.ConfirmResult = true;
        _h.Friends.CreateResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Active("ZYXWVUTS")));

        await Vm.CreateInvitationCommand.ExecuteAsync();

        var confirmation = Assert.Single(_h.Dialogs.Confirmations);
        Assert.Equal(FriendsViewModel.RegenerateTitle, confirmation.Title);
        Assert.Equal(FriendsViewModel.RegenerateMessage, confirmation.Message);
        Assert.Equal(FriendsViewModel.RegenerateAccept, confirmation.Accept);
        Assert.Equal(1, _h.Friends.CreateCalls);
        Assert.Equal(FriendsViewModel.RegeneratedNotice, Vm.InvitationNotice);
        Assert.Equal("ZYXW-VUTS", Vm.InvitationCode);
    }

    // ===================== Revocar =====================

    [Fact]
    public async Task RevokeInvitation_Confirmed_BecomesInactiveWithNotice()
    {
        await LoadWithInvitationAsync(FriendsVmData.Active("ABCDEFGH"));
        _h.Friends.RevokeResults.Enqueue(FriendsResult.Ok());

        await Vm.RevokeInvitationCommand.ExecuteAsync();

        var confirmation = Assert.Single(_h.Dialogs.Confirmations);
        Assert.Equal(FriendsViewModel.RevokeTitle, confirmation.Title);
        Assert.Equal(FriendsViewModel.RevokeAccept, confirmation.Accept);
        Assert.Equal(1, _h.Friends.RevokeCalls);
        Assert.False(Vm.IsInvitationActive);
        Assert.True(Vm.ShowNoInvitation);
        Assert.Equal(FriendsViewModel.RevokedNotice, Vm.InvitationNotice);
        Assert.Null(Vm.InvitationError);
    }

    // ===================== Copiar y compartir =====================
}
