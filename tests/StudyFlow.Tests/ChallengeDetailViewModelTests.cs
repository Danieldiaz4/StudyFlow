using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla de un reto: aceptar con meta, volver a invitar, cancelar como organizador y la baja del invitado (200 o 404).</summary>
public sealed class ChallengeDetailViewModelTests
{
    private static readonly Guid Id = ChallengeTestData.ActiveChallenge;
    private readonly FakeChallengesService _challenges = new();
    private readonly FakeFriendsService _friends = new();
    private readonly FakeApiCallerForViewModel _account = new() { CurrentAccountId = ChallengeTestData.Ana };
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeTimeProvider _time = new(ChallengeTestData.Now);

    private ChallengeDetailViewModel CreateVm() => new(_challenges, _friends, _account, _dialogs, _navigation, _announcer, new FakeHapticService(),
        NullLogger<ChallengeDetailViewModel>.Instance, _time);

    /// <summary>Abre el reto con <paramref name="detail"/> como respuesta del servidor.</summary>
    private async Task<ChallengeDetailViewModel> OpenAsync(ChallengeDetail detail)
    {
        _challenges.DetailResults.Enqueue(ChallengesResult<ChallengeDetail>.Ok(detail));
        var vm = CreateVm();
        vm.ApplyQueryAttributes(ChallengeDetailViewModel.BuildParameters(detail.Id));
        await vm.InitializeAsync();
        return vm;
    }

    [Fact]
    public async Task AcceptCommand_AsksForGoalAndAcceptsWithIt()
    {
        var vm = await OpenAsync(ChallengeTestData.Detail(
            ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Invited, null)));
        _dialogs.PromptResults.Enqueue("90");
        _challenges.AcceptResults.Enqueue(ChallengesResult<ChallengeDetail>.Ok(
            ChallengeTestData.Detail(ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Active, 90))));

        await vm.AcceptCommand.ExecuteAsync();

        Assert.Single(_dialogs.Prompts);
        Assert.Equal((Id, 90), Assert.Single(_challenges.AcceptCalls));
    }

    [Fact]
    public async Task InviteCommand_PendingWithLeftParticipant_OffersLeftFriendAgain()
    {
        var summary = ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Active, 90, isOrganizer: true);
        var vm = await OpenAsync(new ChallengeDetail(summary, new DateOnly(2026, 11, 14), null, false,
        [
            new ChallengeParticipant(ChallengeTestData.Ana, "Ana", ChallengeParticipantState.Active, 90, 0, false, true, true),
            new ChallengeParticipant(ChallengeTestData.Bea, "Bea", ChallengeParticipantState.Left, 60, 0, false, false, false)
        ]));
        _friends.SummaryResults.Enqueue(FriendsVmData.Ok(FriendsVmData.Summary(
            friends: [FriendsVmData.Friend("Bea", ChallengeTestData.Bea), FriendsVmData.Friend("Carla", ChallengeTestData.Carla)])));

        await vm.InviteCommand.ExecuteAsync();

        // Bea sigue en la lista porque salió antes del inicio: se le puede volver a invitar.
        var choice = Assert.Single(_dialogs.Choices);
        Assert.Equal(new[] { "Bea", "Carla" }, choice.Options);
    }

    [Fact]
    public async Task LeaveCommand_OrganizerPending_CancelsTheChallenge()
    {
        var vm = await OpenAsync(ChallengeTestData.Detail(
            ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Active, 90, isOrganizer: true)));
        _challenges.LeaveResults.Enqueue(ChallengesResult<ChallengeDetail>.Ok(ChallengeTestData.Detail(
            ChallengeTestData.Summary(Id, ChallengeStatus.Cancelled, ChallengeParticipantState.Left, 90, isOrganizer: true),
            cancel: ChallengeCancelReason.OrganizerLeft)));
        Assert.True(vm.LeavingCancelsChallenge);

        await vm.LeaveCommand.ExecuteAsync();

        Assert.Single(_dialogs.Confirmations);
        Assert.True(vm.IsCancelled);
    }

    /// <summary>
    /// Regresión: el invitado que sale antes del inicio deja de ver el reto. El servidor responde 200 con un DTO mínimo
    /// (<c>left</c>, <c>pending</c>) o, en versiones anteriores, 404; ambos son una baja correcta, no «Reto no disponible».
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeaveCommand_GuestPendingLeftOrNotFound_AnnouncesLeftAndGoesBack(bool serverReturnsOk)
    {
        var vm = await OpenAsync(ChallengeTestData.Detail(
            ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Active, 90)));
        _challenges.LeaveResults.Enqueue(serverReturnsOk
            ? ChallengesResult<ChallengeDetail>.Ok(ChallengeTestData.Detail(
                ChallengeTestData.Summary(Id, ChallengeStatus.Pending, ChallengeParticipantState.Left, 90)))
            : ChallengesResult<ChallengeDetail>.From(ChallengesResult.Failure(ChallengesResultStatus.NotFound)));

        await vm.LeaveCommand.ExecuteAsync();

        Assert.Empty(_dialogs.Alerts);
        Assert.Contains(ChallengeDetailViewModel.LeftAnnouncement, _announcer.Messages);
        Assert.Equal("..", Assert.Single(_navigation.Navigations).Route);
        Assert.False(vm.ShowUnknown);
    }

    /// <summary>Sin clasificación (§11): la propia persona primero y el resto por nombre, nunca por minutos.</summary>
    [Fact]
    public async Task Participants_MeFirstThenAlphabetical_NeverByMinutes()
    {
        var summary = ChallengeTestData.Summary(Id);
        var vm = await OpenAsync(new ChallengeDetail(summary, new DateOnly(2026, 11, 14), null, false,
        [
            new ChallengeParticipant(ChallengeTestData.Carla, "Carla", ChallengeParticipantState.Active, 60, 3600, true, false, false),
            new ChallengeParticipant(ChallengeTestData.Bea, "bea", ChallengeParticipantState.Active, 60, 600, false, true, false),
            new ChallengeParticipant(ChallengeTestData.Ana, "Zoe", ChallengeParticipantState.Active, 60, 0, false, false, true)
        ]));

        Assert.Equal(new[] { "Zoe", "bea", "Carla" }, vm.Participants.Select(p => p.DisplayName));
    }
}
