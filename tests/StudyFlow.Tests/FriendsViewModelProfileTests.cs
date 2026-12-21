using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Amigos: abrir el perfil de una amistad (solo amistades, no solicitudes) y su fallo de navegación.</summary>
public sealed class FriendsViewModelProfileTests
{
    private static readonly Guid Bea = FriendsVmData.BeaId;

    [Fact]
    public async Task OpenProfileCommand_Friend_NavigatesWithAccountAndName()
    {
        var h = new FriendsHarness();
        await h.LoadAsync(FriendsVmData.Summary(friends: [FriendsVmData.Friend("Beatriz", Bea)]));
        var entry = Assert.Single(h.ViewModel.Groups.SelectMany(g => g));

        await h.ViewModel.OpenProfileCommand.ExecuteAsync(entry);

        var navigation = Assert.Single(h.Navigation.Navigations);
        Assert.Equal(FriendProfileViewModel.Route, navigation.Route);
        Assert.NotNull(navigation.Parameters);
        Assert.Equal(Bea, Assert.IsType<Guid>(navigation.Parameters[FriendProfileViewModel.AccountIdParameter]));
        Assert.Equal("Beatriz", navigation.Parameters[FriendProfileViewModel.DisplayNameParameter]);
        Assert.False(h.ViewModel.HasError);
    }
}
