using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>La cuenta vigente puede conocerse solo tras la primera carga: al volver a la pantalla no debe borrarse nada.</summary>
public sealed class FriendsViewModelAccountIdTests
{
    [Fact]
    public async Task InitializeAsync_AccountIdKnownOnlyAfterLoad_ReappearingDoesNotReset()
    {
        var h = new FriendsHarness();
        h.Account.CurrentAccountId = null;
        // La cuenta pasa a valer Ana durante la primera llamada, como si el almacén de sesión se leyera entonces.
        h.Friends.OnSummaryCall = _ => h.Account.CurrentAccountId = FriendsVmData.AnaId;
        h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)])));
        h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await h.ViewModel.InitializeAsync();
        var firstGroup = h.ViewModel.Groups.Single();
        h.ViewModel.FriendCode = "ABCD-EFGH";

        h.ViewModel.Suspend();
        h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)])));
        h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await h.ViewModel.InitializeAsync();

        Assert.Equal(new[] { "Beatriz" }, h.Names());
        Assert.Same(firstGroup, h.ViewModel.Groups.Single());
        Assert.Equal("ABCD-EFGH", h.ViewModel.FriendCode);
        Assert.True(h.ViewModel.ShowContent);
        Assert.False(h.ViewModel.RequiresSignIn);
        Assert.Equal(2, h.Friends.SummaryCalls.Count);
    }
}
