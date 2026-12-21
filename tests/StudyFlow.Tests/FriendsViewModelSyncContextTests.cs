using StudyFlow.Models;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Camino real de <c>OnAccountChanged</c>: el aviso llega desde otro hilo y debe aplicarse en el contexto de la UI, es
/// decir, solo cuando el contexto de prueba se bombea.
/// </summary>
public sealed class FriendsViewModelSyncContextTests
{
    [Fact]
    public void AccountChangedFromOtherThread_AppliedOnlyWhenQueueIsPumped()
    {
        var previous = SynchronizationContext.Current;
        var ui = new ManualSynchronizationContext();
        var h = new FriendsHarness();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId)])));
            h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));
            var init = h.ViewModel.InitializeAsync();
            Assert.True(init.IsCompletedSuccessfully);
            Assert.Equal(new[] { "Beatriz" }, h.Names());

            // Respuestas para la recarga de la cuenta nueva (Carla); solo se consumen al bombear.
            h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Carla", FriendsVmData.CarlaId)])));
            h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

            // El aviso sale de un hilo del pool: el contexto de la UI lo recibe como Post y lo encola.
            // Espera síncrona a propósito: el test no puede ceder el hilo al contexto manual; el hilo del pool no lo necesita.
#pragma warning disable xUnit1031
            var raise = Task.Run(() => h.Account.SwitchTo(FriendsVmData.CarlaId));
            Assert.True(raise.Wait(SafetyNet.Limit));
#pragma warning restore xUnit1031

            Assert.Equal(1, ui.Pending);
            Assert.Equal(new[] { "Beatriz" }, h.Names());
            Assert.False(h.ViewModel.RequiresSignIn);
            Assert.Equal(0, h.Friends.RevokeCalls);

            Assert.Equal(1, ui.Pump());
            Assert.Equal(0, ui.Pending);
            Assert.Equal(new[] { "Carla" }, h.Names());
            Assert.DoesNotContain("Beatriz", h.Names());
            Assert.False(h.ViewModel.IsInvitationActive);
            Assert.False(h.ViewModel.IsBusy);
            Assert.False(h.ViewModel.HasError);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
