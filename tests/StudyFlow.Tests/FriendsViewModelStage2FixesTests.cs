using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>
/// Regresiones de los detalles de la etapa 2 en «Amigos»: el aviso «Solicitud enviada a…» al cancelar esa solicitud, el
/// texto del comentario obligatorio al repetirlo y el código de invitación tras «Actualizar».
/// </summary>
public sealed class FriendsViewModelStage2FixesTests
{
    private const string ValidCode = "ABCDEFGH";
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Envía una solicitud a Beatriz (aviso visible) y deja la lista con esa solicitud y otra a Carla.</summary>
    private async Task<(FriendEntry Beatriz, FriendEntry Carla)> SendToBeatrizAsync()
    {
        var beatriz = FriendsVmData.Request("Beatriz");
        var carla = FriendsVmData.Request("Carla");
        await _h.LoadAsync(FriendsVmData.Summary(outgoing: [carla]));
        Vm.FriendCode = ValidCode;
        _h.Friends.SendResults.Enqueue(FriendsVmData.Ok(beatriz));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(outgoing: [beatriz, carla])));
        await Vm.SendRequestCommand.ExecuteAsync();
        Assert.True(Vm.HasFriendCodeNotice);
        var outgoing = Vm.Groups.Single(g => g.Kind == FriendEntryKind.Outgoing);
        return (outgoing.Single(e => e.Id == beatriz.Id), outgoing.Single(e => e.Id == carla.Id));
    }

    // ---------- Aviso «Solicitud enviada a…» ----------

    [Fact]
    public async Task CancelRequest_RequestOfSentNotice_ClearsNotice()
    {
        var (beatriz, _) = await SendToBeatrizAsync();
        _h.Friends.CancelResults.Enqueue(FriendsResult.Ok());
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary()));

        await Vm.CancelRequestCommand.ExecuteAsync(beatriz);

        Assert.Null(Vm.FriendCodeNotice);
        Assert.False(Vm.HasFriendCodeNotice);
    }

    // ---------- Comentario obligatorio del reporte ----------

    [Fact]
    public async Task ReportCommand_OtherRepeatedWithoutComment_ShowsErrorAndNoteOnce()
    {
        await _h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")]));
        _h.Dialogs.ChooseResults.Enqueue(FriendsViewModel.ReportReasonLabel(ReportReason.Other));
        _h.Dialogs.PromptResults.Enqueue("");
        _h.Dialogs.PromptResults.Enqueue("   ");
        _h.Dialogs.PromptResults.Enqueue(null);

        await Vm.ReportCommand.ExecuteAsync(Vm.Groups.Single().Single());

        Assert.Equal(3, _h.Dialogs.Prompts.Count);
        Assert.Equal(FriendsViewModel.BuildReportCommentMessage(ReportReason.Other), _h.Dialogs.Prompts[0].Message);
        foreach (var retry in _h.Dialogs.Prompts.Skip(1))
        {
            Assert.Equal("Cuenta brevemente el motivo del reporte. La otra persona no sabrá que la has reportado.", retry.Message);
            Assert.DoesNotContain("qué ha pasado", retry.Message);
        }
        Assert.Empty(_h.Friends.Reports);
    }

    // ---------- Código de invitación tras «Actualizar» (con el servicio real) ----------

    [Fact]
    public async Task Refresh_SameAccount_KeepsCreatedCodeAndAccountChange_HidesIt()
    {
        var handler = new FakeApiHandler();
        var caller = new FakeAuthenticatedApiCaller(FakeApiHandler.AnaId);
        var api = new Conexion(new HttpClient(handler), new FakeConnectivity(), NullLogger<Conexion>.Instance,
            new Uri("https://api.studyflow.test/"));
        using var service = new FriendsService(api, caller, new FakeTimeProvider(FriendsTestData.Now), NullLogger<FriendsService>.Instance);
        var vm = new FriendsViewModel(service, caller, new FakeDialogService(), new FakeNavigationService(), new FakeTextShare(),
            new FakeClipboard(), new FakeAccessibilityAnnouncer(), NullLogger<FriendsViewModel>.Instance,
            new FriendsClock(FriendsTestData.Now));

        void ReplyLoad(bool active)
        {
            handler.Route("friends").Reply(HttpStatusCode.OK, FriendsTestData.Friends());
            handler.Route("friend-requests").Reply(HttpStatusCode.OK, FriendsTestData.Requests([], []));
            handler.Route("invitations/current").Reply(HttpStatusCode.OK,
                FriendsTestData.InvitationStatus(active, active ? FriendsTestData.Expires : null));
        }

        ReplyLoad(active: false);
        await vm.InitializeAsync();
        handler.Route("invitations").Reply(HttpStatusCode.OK, FriendsTestData.Invitation("ABCD2345", FriendsTestData.Expires));
        await vm.CreateInvitationCommand.ExecuteAsync();
        Assert.Equal("ABCD-2345", vm.InvitationCode);

        ReplyLoad(active: true);
        await vm.RefreshCommand.ExecuteAsync();

        Assert.True(vm.HasInvitationCode);
        Assert.Equal("ABCD-2345", vm.InvitationCode);

        ReplyLoad(active: true);
        caller.SwitchAccount(FakeApiHandler.BeaId);
        await vm.WhenAccountChangeHandledAsync().WaitAsync(SafetyNet.Limit, Ct);

        Assert.False(vm.HasInvitationCode);
        Assert.Equal(string.Empty, vm.InvitationCode);
        Assert.True(vm.ShowActiveWithoutCode);
        vm.Suspend();
    }

    [Fact]
    public async Task Reload_SentRequestAcceptedOrRejected_ClearsNotice()
    {
        var (beatriz, carla) = await SendToBeatrizAsync();
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(
            friends: [FriendsVmData.Friend("Beatriz")], outgoing: [FriendsVmData.Request("Carla", carla.Id)])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await Vm.RefreshCommand.ExecuteAsync();

        Assert.False(Vm.HasFriendCodeNotice);
        Assert.DoesNotContain(Vm.Groups.SelectMany(g => g), e => e.Id == beatriz.Id);
    }
}
