using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Carga de la pantalla Amigos: caché, fallos, estados de sesión, grupos y textos de las filas.</summary>
public sealed class FriendsViewModelLoadTests
{
    private static readonly DateTimeOffset Now = FriendsVmData.Now;
    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    // ===================== Carga =====================

    [Fact]
    public async Task InitializeAsync_WithCache_ShowsCacheThenServerResult()
    {
        var cached = FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")], fromCache: true, retrievedAtUtc: Now.AddMinutes(-5));
        var server = FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla")]);
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(cached));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(server));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
        var shownWhenServerAsked = new List<string>();
        _h.Friends.OnSummaryCall = forceRefresh =>
        {
            if (forceRefresh) shownWhenServerAsked.AddRange(_h.Names());
        };

        await Vm.InitializeAsync();

        Assert.Equal(new[] { false, true }, _h.Friends.SummaryCalls);
        Assert.Equal(new[] { "Beatriz" }, shownWhenServerAsked);
        Assert.Equal(new[] { "Carla" }, _h.Names());
        Assert.True(Vm.ShowContent);
        Assert.Null(Vm.ErrorMessage);
    }

    [Fact]
    public async Task RefreshCommand_FailsWithLastKnownValue_ShowsDataWithStaleNoticeAndError()
    {
        // Ahora son las 11:00 en la zona de prueba; la copia es de las 10:00.
        var cached = FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")], retrievedAtUtc: Now.AddHours(-1));
        await _h.LoadAsync(cached);
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Fail(FriendsResultStatus.NoNetwork, cached));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await Vm.RefreshCommand.ExecuteAsync();

        Assert.Equal(new[] { "Beatriz" }, _h.Names());
        Assert.Equal("Mostrando los datos de las 10:00; pueden no estar actualizados.", Vm.StaleNotice);
        Assert.True(Vm.HasStaleNotice);
        Assert.Equal(FriendsViewModel.NoNetworkMessage, Vm.ErrorMessage);
        Assert.Equal(FriendsViewModel.NoNetworkMessage, Assert.Single(_h.Announcer.Messages));
    }

    [Fact]
    public async Task InitializeAsync_FailsWithoutCache_ShowsInvitationUnknownAndError()
    {
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Fail<FriendsSummary>(FriendsResultStatus.NoNetwork));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Fail<InvitationState>(FriendsResultStatus.ServerUnavailable));

        await Vm.InitializeAsync();

        Assert.True(Vm.ShowContent);
        Assert.True(Vm.ShowInvitationUnknown);
        Assert.Equal(FriendsViewModel.NoNetworkMessage, Vm.ErrorMessage);
        Assert.Equal(FriendsViewModel.ServerUnavailableMessage, Vm.InvitationError);
        Assert.Empty(Vm.Groups);
        Assert.False(Vm.HasStaleNotice);
    }

    // ===================== Sesión =====================

    [Fact]
    public async Task InitializeAsync_AccountChangedResult_IsNotShownAndReloadsSilently()
    {
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Fail<FriendsSummary>(FriendsResultStatus.AccountChanged));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Active()));

        await Vm.InitializeAsync();

        Assert.Equal(new[] { false, false }, _h.Friends.SummaryCalls);
        Assert.Equal(new[] { "Beatriz" }, _h.Names());
        Assert.True(Vm.IsInvitationActive);
        Assert.Null(Vm.ErrorMessage);
        Assert.False(Vm.RequiresSignIn);
        Assert.Empty(_h.Announcer.Messages);
    }

    // ===================== Cancelación y operaciones en curso =====================

    [Fact]
    public async Task Suspend_WhileLoading_DiscardsResultWhenItArrives()
    {
        var gate = new TaskCompletionSource();
        _h.Friends.SummaryGate = gate;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla")])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Active()));

        var init = Vm.InitializeAsync();
        Vm.Suspend();
        gate.SetResult();
        await init;

        Assert.Empty(Vm.Groups);
        Assert.Null(Vm.Invitation);
        Assert.False(Vm.ShowContent);
        Assert.False(Vm.IsBusy);
        Assert.False(Vm.HasError);
    }

    // ===================== Grupos =====================

    [Fact]
    public async Task Groups_ShowIncomingOutgoingThenFriends_WithSummaries()
    {
        await _h.LoadAsync(FriendsVmData.Summary(
            friends: [FriendsVmData.Friend("Beatriz")],
            incoming: [FriendsVmData.Request("Ana"), FriendsVmData.Request("Luis")],
            outgoing: [FriendsVmData.Request("Carla")]));

        Assert.Equal(new[] { FriendEntryKind.Incoming, FriendEntryKind.Outgoing, FriendEntryKind.Friend }, Vm.Groups.Select(g => g.Kind).ToArray());
        Assert.Equal("Solicitudes recibidas", Vm.Groups[0].Title);
        Assert.Equal("2 solicitudes · acepta o rechaza", Vm.Groups[0].Summary);
        Assert.Equal("1 solicitud · esperando respuesta", Vm.Groups[1].Summary);
        Assert.Equal("1 amigo", Vm.Groups[2].Summary);
    }

    // ===================== Textos de las filas =====================

    // ===================== Mensajes =====================
}
