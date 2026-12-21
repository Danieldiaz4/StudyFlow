using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla «Nuevo reto»: límite de invitados y navegación al reto creado.</summary>
public sealed class CreateChallengeViewModelTests
{
    private readonly FakeChallengesService _challenges = new();
    private readonly FakeFriendsService _friends = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();

    private CreateChallengeViewModel CreateVm() =>
        new(_challenges, _friends, _navigation, _announcer, NullLogger<CreateChallengeViewModel>.Instance);

    [Fact]
    public async Task ToggleFriend_SixthFriend_IsRejected()
    {
        var friends = Enumerable.Range(1, ChallengeRules.MaxInvitees + 1)
            .Select(i => FriendsVmData.Friend($"Amiga {i}", Guid.NewGuid()))
            .ToArray();
        _friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(friends)));
        var vm = CreateVm();
        await vm.InitializeAsync();

        // Regresión: la lista se pide al servidor, no a la caché (una amistad recién aceptada no aparecía).
        Assert.Equal([true], _friends.SummaryCalls);
        for (var i = 0; i < ChallengeRules.MaxInvitees; i++) vm.Friends[i].IsSelected = true;
        var sixth = vm.Friends[ChallengeRules.MaxInvitees];
        sixth.IsSelected = true;

        Assert.Equal(ChallengeRules.MaxInvitees, vm.SelectedCount);
        Assert.False(sixth.IsSelected);
        Assert.False(sixth.IsSelectable);
    }

    [Fact]
    public async Task CreateCommand_Created_OpensDetailOfNewChallenge()
    {
        _friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary()));
        var detail = ChallengeTestData.Detail(ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge, ChallengeStatus.Pending));
        _challenges.CreateResults.Enqueue(ChallengesResult<ChallengeDetail>.Ok(detail));
        var vm = CreateVm();
        await vm.InitializeAsync();
        vm.Title = "Repaso";

        await vm.CreateCommand.ExecuteAsync();

        var navigation = Assert.Single(_navigation.Navigations);
        Assert.Equal($"../{ChallengeDetailViewModel.Route}", navigation.Route);
        Assert.Equal(detail.Id, navigation.Parameters![ChallengeDetailViewModel.ChallengeIdParameter]);
    }
}
