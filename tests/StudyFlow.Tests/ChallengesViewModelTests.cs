using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla «Retos»: secciones no vacías en orden y la caché mostrada antes de la respuesta del servidor.</summary>
public sealed class ChallengesViewModelTests
{
    private static readonly DateTimeOffset Now = ChallengeTestData.Now;
    private readonly FakeChallengesService _challenges = new();
    private readonly FakeApiCallerForViewModel _account = new() { CurrentAccountId = ChallengeTestData.Ana };
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeTimeProvider _time = new(ChallengeTestData.Now);

    private ChallengesViewModel CreateVm() =>
        new(_challenges, _account, _navigation, _announcer, NullLogger<ChallengesViewModel>.Instance, _time);

    [Fact]
    public async Task InitializeAsync_InvitationAndFinishedOnly_ShowsNonEmptySectionsInOrder()
    {
        var invitation = ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge, ChallengeStatus.Pending,
            ChallengeParticipantState.Invited, null);
        var finished = ChallengeTestData.Summary(ChallengeTestData.OtherChallenge, ChallengeStatus.Succeeded);
        _challenges.OverviewResults.Enqueue(ChallengesResult<ChallengesOverview>.Ok(ChallengesOverview.From(new[] { invitation, finished }, Now)));
        var vm = CreateVm();

        await vm.InitializeAsync();

        Assert.Equal(new[] { ChallengeGroupKind.Invitations, ChallengeGroupKind.Finished }, vm.Groups.Select(g => g.Kind));
    }

    [Fact]
    public async Task InitializeAsync_CachedList_ShowsCacheBeforeServerRefresh()
    {
        _challenges.CachedOverview = ChallengesOverview.From(new[] { ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge) }, Now) with
        {
            IsFromCache = true
        };
        _challenges.OverviewResults.Enqueue(ChallengesResult<ChallengesOverview>.Ok(
            ChallengesOverview.From(new[] { ChallengeTestData.Summary(ChallengeTestData.OtherChallenge, ChallengeStatus.Succeeded) }, Now)));
        var vm = CreateVm();
        ChallengeGroupKind[]? shownWhenServerAnswered = null;
        _challenges.OnOverviewCall = _ => shownWhenServerAnswered = vm.Groups.Select(g => g.Kind).ToArray();

        await vm.InitializeAsync();

        // Al pedir la lista al servidor ya se veía la caché («En curso»); después llega la respuesta («Terminados»).
        Assert.Equal(new[] { ChallengeGroupKind.InProgress }, shownWhenServerAnswered);
        Assert.Equal(new[] { ChallengeGroupKind.Finished }, vm.Groups.Select(g => g.Kind));
        Assert.Equal(new[] { true }, _challenges.OverviewForceRefreshCalls);
    }

    /// <summary>Hero (§11): caras del reto en curso solo desde la caché en memoria del detalle, sin pedir un detalle nuevo.</summary>
    [Fact]
    public async Task InitializeAsync_ActiveChallengeWithCachedDetail_HeroShowsFacesWithoutNewRequests()
    {
        var summary = ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge);
        _challenges.CachedDetails[summary.Id] = new ChallengeDetail(summary, new DateOnly(2026, 11, 14), null, false,
        [
            new ChallengeParticipant(ChallengeTestData.Bea, "Bea", ChallengeParticipantState.Active, 60, 3600, true, false, false),
            new ChallengeParticipant(ChallengeTestData.Ana, "Ana", ChallengeParticipantState.Active, 60, 0, false, true, true)
        ]);
        _challenges.OverviewResults.Enqueue(ChallengesResult<ChallengesOverview>.Ok(ChallengesOverview.From(new[] { summary }, Now)));
        var vm = CreateVm();

        await vm.InitializeAsync();

        // Sin respuestas de detalle preparadas: cualquier petición nueva habría fallado.
        Assert.False(vm.HasError);
        Assert.Equal(new[] { "Ana", "Bea" }, vm.Hero!.Participants.Select(p => p.DisplayName));
    }

    /// <summary>Aceptar desde la lista: pide la meta, llama al servicio y vuelve a leer la lista (sin la invitación).</summary>
    [Fact]
    public async Task AcceptInvitationCommand_ValidGoal_AcceptsAndReloadsList()
    {
        var invitation = ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge, ChallengeStatus.Pending,
            ChallengeParticipantState.Invited, null);
        var accepted = ChallengeTestData.Summary(ChallengeTestData.ActiveChallenge, goal: 90);
        _challenges.OverviewResults.Enqueue(ChallengesResult<ChallengesOverview>.Ok(ChallengesOverview.From(new[] { invitation }, Now)));
        _challenges.AcceptResults.Enqueue(ChallengesResult<ChallengeDetail>.Ok(ChallengeTestData.Detail(accepted)));
        _challenges.OverviewResults.Enqueue(ChallengesResult<ChallengesOverview>.Ok(ChallengesOverview.From(new[] { accepted }, Now)));
        var dialogs = new FakeDialogService();
        dialogs.PromptResults.Enqueue("90");
        var vm = new ChallengesViewModel(_challenges, _account, _navigation, _announcer, NullLogger<ChallengesViewModel>.Instance,
            _time, dialogs: dialogs);
        await vm.InitializeAsync();

        await vm.AcceptInvitationCommand.ExecuteAsync(vm.Groups.Single().Single());

        Assert.Equal(new[] { (ChallengeTestData.ActiveChallenge, 90) }, _challenges.AcceptCalls);
        Assert.Equal(new[] { ChallengeGroupKind.InProgress }, vm.Groups.Select(g => g.Kind));
    }
}
