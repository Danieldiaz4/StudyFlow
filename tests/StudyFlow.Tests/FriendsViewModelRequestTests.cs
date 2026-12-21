using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Añadir amigo con un código, aceptar, rechazar, cancelar y eliminar amistades.</summary>
public sealed class FriendsViewModelRequestTests
{
    private const string ValidCode = "ABCDEFGH";
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private static FriendsResult<T> Failed<T>(FriendsResultStatus status) => FriendsVmData.Fail<T>(status);

    // ===================== Añadir amigo: validación local =====================

    [Fact]
    public async Task SendRequest_InvalidLength_ValidatesLocallyWithoutCallingService()
    {
        await _h.LoadAsync(FriendsVmData.Summary());
        Vm.FriendCode = "ABC";

        await Vm.SendRequestCommand.ExecuteAsync();

        Assert.Equal("El código tiene 8 letras o números.", Vm.FriendCodeError);
        Assert.True(Vm.HasFriendCodeError);
        Assert.Empty(_h.Friends.SendCodes);
        Assert.Equal(Vm.FriendCodeError, Assert.Single(_h.Announcer.Messages));
    }

    // ===================== Añadir amigo: resultados =====================

    [Fact]
    public async Task SendRequest_Success_ClearsCodeShowsNoticeAndReloads()
    {
        await _h.LoadAsync(FriendsVmData.Summary());
        Vm.FriendCode = "abcd-efgh";
        var beatriz = FriendsVmData.Request("Beatriz");
        _h.Friends.SendResults.Enqueue(FriendsVmData.Ok(beatriz));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(outgoing: [beatriz])));

        await Vm.SendRequestCommand.ExecuteAsync();

        Assert.Equal(new[] { "abcd-efgh" }, _h.Friends.SendCodes);
        Assert.Equal(string.Empty, Vm.FriendCode);
        Assert.Equal("Solicitud enviada a Beatriz. Aparecerá en «Solicitudes enviadas» hasta que responda.", Vm.FriendCodeNotice);
        Assert.True(Vm.HasFriendCodeNotice);
        Assert.Null(Vm.FriendCodeError);
        Assert.Equal(Vm.FriendCodeNotice, Assert.Single(_h.Announcer.Messages));
        Assert.Equal(new[] { false, false }, _h.Friends.SummaryCalls);
        Assert.Equal(FriendEntryKind.Outgoing, Assert.Single(Vm.Groups).Kind);
    }

    [Theory]
    [InlineData(FriendsResultStatus.AlreadyFriends)]
    [InlineData(FriendsResultStatus.RequestAlreadyPending)]
    public async Task SendRequest_AlreadyFriendsOrPending_ShowsMessageAndForcesReload(FriendsResultStatus status)
    {
        var expected = status == FriendsResultStatus.AlreadyFriends
            ? FriendsViewModel.AlreadyFriendsMessage
            : FriendsViewModel.RequestAlreadyPendingMessage;
        await _h.LoadAsync(FriendsVmData.Summary());
        Vm.FriendCode = ValidCode;
        _h.Friends.SendResults.Enqueue(Failed<FriendRequestItem>(status));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")])));

        await Vm.SendRequestCommand.ExecuteAsync();

        Assert.Equal(expected, Vm.FriendCodeError);
        Assert.Equal(new[] { false, true }, _h.Friends.SummaryCalls);
        Assert.Equal(new[] { "Beatriz" }, _h.Names());
    }

    // ===================== Aceptar, rechazar, cancelar =====================

    [Fact]
    public async Task Accept_Success_AnnouncesAndReloads()
    {
        var requestId = Guid.NewGuid();
        var accountId = FriendsVmData.BeaId;
        await _h.LoadAsync(FriendsVmData.Summary(incoming: [FriendsVmData.Request("Ana", requestId)]));
        var entry = Vm.Groups[0][0];
        _h.Friends.AcceptResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Friend("Ana", accountId)));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Ana", accountId)])));

        await Vm.AcceptCommand.ExecuteAsync(entry);

        Assert.Equal(new[] { requestId }, _h.Friends.Accepted);
        Assert.Equal("Ahora Ana y tú sois amigos.", Assert.Single(_h.Announcer.Messages));
        Assert.Equal(new[] { false, false }, _h.Friends.SummaryCalls);
        Assert.Equal(FriendEntryKind.Friend, Assert.Single(Vm.Groups).Kind);
        Assert.Empty(_h.Dialogs.Alerts);
    }

    // ===================== Eliminar amigo =====================

    [Fact]
    public async Task RemoveFriend_Confirmed_RemovesByAccountIdAndAnnounces()
    {
        await _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)]));
        var entry = Vm.Groups[0][0];
        _h.Friends.RemoveResults.Enqueue(FriendsResult.Ok());
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary()));

        await Vm.RemoveFriendCommand.ExecuteAsync(entry);

        var confirmation = Assert.Single(_h.Dialogs.Confirmations);
        Assert.Equal(FriendsViewModel.RemoveTitle, confirmation.Title);
        Assert.Equal(FriendsViewModel.BuildRemoveMessage(entry), confirmation.Message);
        Assert.Equal(FriendsViewModel.RemoveAccept, confirmation.Accept);
        Assert.Equal(new[] { FriendsVmData.BeaId }, _h.Friends.Removed);
        Assert.Equal("Beatriz ya no está en tus amigos.", Assert.Single(_h.Announcer.Messages));
    }

    // ===================== Filas de otro tipo o nulas =====================

    // ===================== Una operación a la vez =====================

    [Fact]
    public async Task WhileRefreshing_OtherOperationsCannotRun()
    {
        await _h.LoadAsync(FriendsVmData.Summary(
            friends: [FriendsVmData.Friend("Beatriz")],
            incoming: [FriendsVmData.Request("Ana")]));
        var incoming = Vm.Groups.Single(g => g.Kind == FriendEntryKind.Incoming)[0];
        var friend = Vm.Groups.Single(g => g.Kind == FriendEntryKind.Friend)[0];
        var gate = new TaskCompletionSource();
        _h.Friends.SummaryGate = gate;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary()));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        var refresh = Vm.RefreshCommand.ExecuteAsync();

        Assert.True(Vm.IsBusy);
        Assert.False(Vm.IsIdle);
        Assert.False(Vm.RefreshCommand.CanExecute(null));
        Assert.False(Vm.CreateInvitationCommand.CanExecute(null));
        Assert.False(Vm.SendRequestCommand.CanExecute(null));

        Vm.FriendCode = ValidCode;
        await Vm.SendRequestCommand.ExecuteAsync();
        await Vm.CreateInvitationCommand.ExecuteAsync();
        await Vm.AcceptCommand.ExecuteAsync(incoming);
        await Vm.RemoveFriendCommand.ExecuteAsync(friend);

        Assert.Empty(_h.Friends.SendCodes);
        Assert.Equal(0, _h.Friends.CreateCalls);
        Assert.Empty(_h.Friends.Accepted);
        Assert.Empty(_h.Friends.Removed);
        Assert.Empty(_h.Dialogs.Confirmations);

        gate.SetResult();
        await refresh;

        Assert.True(Vm.IsIdle);
        Assert.Equal(new[] { false, true }, _h.Friends.SummaryCalls);
    }
}
