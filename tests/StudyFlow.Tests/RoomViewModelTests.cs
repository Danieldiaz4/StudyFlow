using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla de sala: consultas con espera creciente, pausa en segundo plano, sala desaparecida y «Salir igualmente».</summary>
public sealed class RoomViewModelTests : IAsyncDisposable
{
    private static readonly Guid RoomId = RoomsFakeData.RoomId;

    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(RoomsFakeData.Origin, TimeSpan.Zero));
    private readonly FakeRoomsService _rooms = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private RoomViewModel CreateViewModel() =>
        new(_rooms, _database.Db, _dialogs, _navigation, new FakeShare(), new FakeClipboard(),
            new FakeAccessibilityAnnouncer(), NullLogger<RoomViewModel>.Instance, new KeyboardShortcutDispatcher(), dispatcher: null, time: _time);

    /// <summary>Abre la página de la sala como lo hace la navegación (parámetro <c>roomId</c>).</summary>
    private async Task<RoomViewModel> OpenAsync(RoomState? current = null)
    {
        _rooms.CurrentRoom = current;
        // El primer sondeo trae la sala del servidor: que coincida con la fijada, o el estado de prueba se pisaría.
        if (current is not null) _rooms.Default = RoomsFakeData.Ok(current);
        var vm = CreateViewModel();
        vm.ApplyQueryAttributes(RoomViewModel.BuildParameters(RoomId));
        await vm.InitializeAsync();
        return vm;
    }

    /// <summary>Cede el control hasta que se cumpla la condición (las consultas avanzan en continuaciones asíncronas).</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 10_000 && !condition(); i++)
        {
            await Task.Yield();
        }

        Assert.True(condition(), "La condición no se cumplió a tiempo.");
    }

    [Fact]
    public async Task NetworkFailures_BackOffFromFiveToTenToTwentySecondsAndStayAtTwenty()
    {
        _rooms.Default = RoomsFakeData.Failure(RoomsResultStatus.NoNetwork);
        var vm = await OpenAsync();
        await WaitUntilAsync(() => vm.ConsecutiveFailures == 1);
        Assert.Equal(TimeSpan.FromSeconds(10), vm.CurrentPollDelay);

        var calls = _rooms.RefreshCalls;
        _time.Advance(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => vm.ConsecutiveFailures == 2);
        Assert.Equal(TimeSpan.FromSeconds(20), vm.CurrentPollDelay);
        Assert.Equal(calls + 1, _rooms.RefreshCalls);

        _time.Advance(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => vm.ConsecutiveFailures == 3);
        Assert.Equal(TimeSpan.FromSeconds(20), vm.CurrentPollDelay);

        vm.Suspend();
    }

    [Fact]
    public async Task EnterBackground_StopsPolling_AndReturnToForegroundQueriesAtOnce()
    {
        var vm = await OpenAsync();
        vm.EnterBackground();
        var callsInBackground = _rooms.RefreshCalls;

        _time.Advance(TimeSpan.FromMinutes(1));
        await Task.Yield();
        Assert.Equal(callsInBackground, _rooms.RefreshCalls);

        await vm.ReturnToForegroundAsync();

        Assert.True(_rooms.RefreshCalls > callsInBackground);
        Assert.True(vm.IsPolling);
        vm.Suspend();
        Assert.Equal(0, _rooms.Subscribers);
    }

    [Fact]
    public async Task RoomGone_ShowsOneAlertAndLeavesThePage()
    {
        _rooms.Default = RoomsFakeData.Failure(RoomsResultStatus.NotFound);

        await OpenAsync();
        await WaitUntilAsync(() => _navigation.Navigations.Count > 0);

        Assert.Single(_dialogs.Alerts);
        Assert.Equal("..", _navigation.Navigations[0].Route);
    }

    [Fact]
    public async Task LeaveWithoutNetwork_OffersLeavingAnywayAndFinishesLocally()
    {
        _dialogs.ConfirmResult = true;
        _rooms.LeaveStatus = RoomsResultStatus.NoNetwork;
        // «Salir igualmente» solo se ofrece para una sala que este dispositivo sigue (con su objetivo local).
        _rooms.HasActiveRoom = true;
        var vm = await OpenAsync(RoomsFakeData.State(RoomStatus.Running, isOrganizer: false, goalId: "goal-1"));

        vm.LeaveCommand.Execute(null);
        await WaitUntilAsync(() => _rooms.LeaveLocallyCalls == 1);

        Assert.Equal(1, _rooms.LeaveCalls);
        Assert.Contains(_dialogs.Confirmations, c => c.Title == RoomMessages.LeaveOfflineTitle && c.Accept == RoomMessages.LeaveAnywayAction);
        vm.Suspend();
    }

    /// <summary>Plan de bloques (§10): hechos y bloque actual según la fase; el descanso cuenta su bloque como hecho.</summary>
    [Theory]
    [InlineData(RoomStatus.Lobby, RoomPhaseKind.None, 0, 0, -1)]
    [InlineData(RoomStatus.Running, RoomPhaseKind.Study, 2, 1, 1)]
    [InlineData(RoomStatus.Paused, RoomPhaseKind.Break, 2, 2, -1)]
    [InlineData(RoomStatus.Ended, RoomPhaseKind.None, 0, 4, -1)]
    public void PlanSegments_ByPhase_DoneAndCurrentBlock(RoomStatus status, RoomPhaseKind kind, int block, int done, int current)
    {
        var phase = new RoomPhase(kind, block, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(115));

        Assert.Equal((done, current), RoomViewModel.PlanSegments(status, phase, blocks: 4));
    }
}
