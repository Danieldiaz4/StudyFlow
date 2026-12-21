using System.Collections.Specialized;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Recargar la lista no sustituye grupos ni filas que no cambian (la lista no salta al principio).</summary>
public sealed class FriendsViewModelListIdentityTests
{
    private static readonly Guid RequestId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    private readonly FriendsHarness _h = new();

    private FriendsViewModel Vm => _h.ViewModel;

    [Fact]
    public async Task ApplySummary_SameData_KeepsGroupInstances()
    {
        var request = FriendsVmData.Request("Carla", RequestId);
        var friend = FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId);
        var summary = FriendsVmData.Summary(friends: [friend], incoming: [request]);
        await _h.LoadAsync(summary);
        var before = Vm.Groups.ToList();
        var changes = 0;
        Vm.Groups.CollectionChanged += (_, _) => changes++;
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(summary));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await Vm.RefreshCommand.ExecuteAsync();

        Assert.Equal(2, before.Count);
        for (var i = 0; i < before.Count; i++) Assert.Same(before[i], Vm.Groups[i]);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task ApplySummary_SameKindsDifferentEntries_ReplacesOnlyChangedGroup()
    {
        var request = FriendsVmData.Request("Carla", RequestId);
        var friend = FriendsVmData.Friend("Beatriz", FriendsVmData.BeaId);
        await _h.LoadAsync(FriendsVmData.Summary(friends: [friend], incoming: [request]));
        var incomingGroup = Vm.Groups[0];
        var events = new List<NotifyCollectionChangedEventArgs>();
        Vm.Groups.CollectionChanged += (_, e) => events.Add(e);
        var newFriend = FriendsVmData.Friend("Dani", FriendsVmData.CarlaId);
        _h.Friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends: [friend, newFriend], incoming: [request])));
        _h.Friends.InvitationResults.Enqueue(FriendsVmData.Ok(InvitationState.Inactive));

        await Vm.RefreshCommand.ExecuteAsync();

        var single = Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Replace, single.Action);
        Assert.Equal(1, single.NewStartingIndex);
        Assert.Same(incomingGroup, Vm.Groups[0]);
        Assert.Equal(2, Vm.Groups[1].Count);
    }
}
