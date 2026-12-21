using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla de salas: crear y abrir la sala, y sala abierta en otro dispositivo.</summary>
public sealed class RoomsViewModelTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeRoomsService _rooms = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeDialogService _dialogs = new();

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    private RoomsViewModel CreateViewModel()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(RoomsFakeData.Origin, TimeSpan.Zero));
        var session = new StudySessionService(_database.Db, time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        return new RoomsViewModel(_rooms, _database.Db, session, _navigation, new FakeAccessibilityAnnouncer(),
            NullLogger<RoomsViewModel>.Instance, _dialogs);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 10_000 && !condition(); i++)
        {
            await Task.Yield();
        }

        Assert.True(condition(), "La condición no se cumplió a tiempo.");
    }

    [Fact]
    public async Task Create_WithGoalAndValidPlan_CallsTheServiceAndOpensTheRoom()
    {
        var goal = new StudyGoal { Title = "Cálculo", Status = GoalStatus.PorEmpezar };
        await _database.Db.SaveGoalAsync(goal, new StudyTopic { Name = "Matemáticas" });
        var vm = CreateViewModel();
        await vm.InitializeAsync();
        vm.SelectedGoal = vm.Goals.Single();
        vm.StudyMinutesText = "25";
        vm.BreakMinutesText = "5";
        vm.BlocksText = "2";

        vm.CreateCommand.Execute(null);
        await WaitUntilAsync(() => _navigation.Navigations.Count > 0);

        Assert.Equal(1, _rooms.CreateCalls);
        Assert.Equal(RoomViewModel.Route, _navigation.Navigations[0].Route);
        Assert.Equal(RoomsFakeData.RoomId, _navigation.Navigations[0].Parameters![RoomViewModel.RoomIdParameter]);
    }

    [Fact]
    public async Task RoomOnAnotherDevice_OffersOpeningIt_AndLeavingItFromHere()
    {
        var otherDevice = RoomsFakeData.State(goalId: null);
        _rooms.CurrentResult = RoomsResult<RoomState?>.Ok(otherDevice, null);
        var vm = CreateViewModel();
        await vm.InitializeAsync();

        Assert.True(vm.HasOtherDeviceRoom);

        vm.OpenUntrackedRoomCommand.Execute(null);
        await WaitUntilAsync(() => _navigation.Navigations.Count > 0);
        Assert.Equal(RoomViewModel.Route, _navigation.Navigations[0].Route);

        _dialogs.ConfirmResult = true;
        vm.LeaveUntrackedRoomCommand.Execute(null);
        await WaitUntilAsync(() => _rooms.LeaveCalls == 1);
    }

    /// <summary>Sin red al comprobar la sala: crear y unirse quedan deshabilitados y se avisa, aunque se vea el formulario.</summary>
    [Fact]
    public async Task InitializeAsync_NoNetwork_DisablesCreateAndJoin()
    {
        _rooms.CurrentResult = RoomsResult<RoomState?>.From(RoomsResult.Failure(RoomsResultStatus.NoNetwork));
        var vm = CreateViewModel();

        await vm.InitializeAsync();

        Assert.True(vm.ShowForms);
        Assert.True(vm.ShowOfflineNotice);
        Assert.False(vm.CreateCommand.CanExecute(null));
        Assert.False(vm.JoinCommand.CanExecute(null));
    }
}
