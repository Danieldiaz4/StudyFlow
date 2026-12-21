using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Amigos: hoja «Más», bloquear y reportar (motivo, comentario y oferta de bloqueo).</summary>
public sealed class FriendsViewModelBlockReportTests
{
    private const string BeaName = "Beatriz";
    private static readonly Guid Bea = FriendsVmData.BeaId;
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FriendEntry BeaEntry() => Vm.Groups.Single(g => g.Kind == FriendEntryKind.Friend).Single();

    private Task LoadWithBeaAsync() =>
        _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend(BeaName, Bea)]), FriendsVmData.Active("ABCDEFGH"));

    /// <summary>Respuesta de recarga del resumen (vacío) y del código, para las operaciones que recargan.</summary>
    private void PrepareReload()
    {
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary()));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
    }

    private static BlockedAccountItem BlockedItem() => new(Bea, BeaName, FriendsVmData.Now);

    // ---------- Hoja «Más» ----------

    [Fact]
    public async Task MoreActionsCommand_Friend_OffersRowActionsWithBlockDestructiveAndOpensProfile()
    {
        await LoadWithBeaAsync();
        _h.Dialogs.ChooseResults.Enqueue(FriendsViewModel.ViewProfileAction);

        await Vm.MoreActionsCommand.ExecuteAsync(BeaEntry());

        var choice = Assert.Single(_h.Dialogs.Choices);
        Assert.Equal(FriendsViewModel.BlockAction, choice.Destruction);
        Assert.Equal([FriendsViewModel.ViewProfileAction, FriendsViewModel.RemoveFriendAction, FriendsViewModel.ReportAction], choice.Options);
        Assert.Equal(FriendProfileViewModel.Route, Assert.Single(_h.Navigation.Navigations).Route);
    }

    [Fact]
    public async Task MoreActionsCommand_AccountChangedWhileSheetOpen_DiscardsChoice()
    {
        await LoadWithBeaAsync();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Dialogs.ChooseGate = gate;
        PrepareReload();

        var more = Vm.MoreActionsCommand.ExecuteAsync(BeaEntry());
        await _h.Dialogs.ChooseStarted.Task.WaitAsync(SafetyNet.Limit, Ct);
        _h.Account.SwitchTo(FriendsVmData.CarlaId);
        gate.SetResult(FriendsViewModel.BlockAction);
        await more;

        Assert.Empty(_h.Dialogs.Confirmations);
        Assert.Empty(_h.Friends.Blocks);
    }

    // ---------- Bloquear ----------

    [Fact]
    public async Task BlockCommand_Confirmed_BlocksAnnouncesAndReloadsSummary()
    {
        await LoadWithBeaAsync();
        var entry = BeaEntry();
        _h.Friends.BlockResults.Enqueue(FriendsVmData.Ok(BlockedItem()));
        PrepareReload();

        await Vm.BlockCommand.ExecuteAsync(entry);

        var confirmation = Assert.Single(_h.Dialogs.Confirmations);
        Assert.Equal(FriendsViewModel.BlockTitle, confirmation.Title);
        Assert.Equal(FriendsViewModel.BuildBlockMessage(entry), confirmation.Message);
        Assert.Equal(FriendsViewModel.BlockAccept, confirmation.Accept);
        Assert.Equal(new[] { Bea }, _h.Friends.Blocks);
        Assert.Contains(FriendsViewModel.BuildBlockedAnnouncement(entry), _h.Announcer.Messages);
        Assert.Empty(_h.Names());
        Assert.Empty(_h.Dialogs.Alerts);
    }

    // ---------- Reportar ----------

    [Fact]
    public async Task ReportCommand_OtherWithComment_SendsReasonAndTrimmedComment()
    {
        await LoadWithBeaAsync();
        var entry = BeaEntry();
        _h.Dialogs.ChooseResults.Enqueue(FriendsViewModel.ReportReasonLabel(ReportReason.Other));
        _h.Dialogs.PromptResults.Enqueue("  Me insulta  ");
        _h.Friends.ReportResults.Enqueue(FriendsResult.Ok());
        _h.Dialogs.ConfirmResult = false;

        await Vm.ReportCommand.ExecuteAsync(entry);

        Assert.Equal(new[] { (Bea, ReportReason.Other, (string?)"Me insulta") }, _h.Friends.Reports);
        Assert.Contains(FriendsViewModel.ReportSentTitle, _h.Announcer.Messages);
        var offer = Assert.Single(_h.Dialogs.Confirmations);
        Assert.Equal(FriendsViewModel.ReportSentTitle, offer.Title);
        Assert.Equal(FriendsViewModel.BuildOfferBlockMessage(entry), offer.Message);
        Assert.Empty(_h.Friends.Blocks);
        Assert.Empty(_h.Dialogs.Alerts);
    }

    [Fact]
    public async Task ReportCommand_OtherWithoutComment_AsksAgainKeepingReasonAndExplaining()
    {
        await LoadWithBeaAsync();
        _h.Dialogs.ChooseResults.Enqueue(FriendsViewModel.ReportReasonLabel(ReportReason.Other));
        _h.Dialogs.PromptResults.Enqueue("");
        _h.Dialogs.PromptResults.Enqueue("Por fin");
        _h.Friends.ReportResults.Enqueue(FriendsResult.Ok());
        _h.Dialogs.ConfirmResult = false;

        await Vm.ReportCommand.ExecuteAsync(BeaEntry());

        Assert.Equal(2, _h.Dialogs.Prompts.Count);
        Assert.StartsWith("Cuenta brevemente el motivo del reporte.", _h.Dialogs.Prompts[1].Message);
        Assert.Equal("", _h.Dialogs.Prompts[1].InitialValue);
        Assert.Equal(new[] { (Bea, ReportReason.Other, (string?)"Por fin") }, _h.Friends.Reports);
    }

    [Fact]
    public async Task ReportCommand_OfferToBlockAccepted_BlocksAfterReport()
    {
        await LoadWithBeaAsync();
        _h.Dialogs.ChooseResults.Enqueue(FriendsViewModel.ReportReasonLabel(ReportReason.Spam));
        _h.Dialogs.PromptResults.Enqueue("");
        _h.Friends.ReportResults.Enqueue(FriendsResult.Ok());
        _h.Friends.BlockResults.Enqueue(FriendsVmData.Ok(BlockedItem()));
        PrepareReload();
        _h.Dialogs.ConfirmResult = true;
        var entry = BeaEntry();

        await Vm.ReportCommand.ExecuteAsync(entry);

        Assert.Equal(new[] { Bea }, _h.Friends.Blocks);
        Assert.Contains(FriendsViewModel.BuildBlockedAnnouncement(entry), _h.Announcer.Messages);
        Assert.Empty(_h.Dialogs.Alerts);
    }
}
