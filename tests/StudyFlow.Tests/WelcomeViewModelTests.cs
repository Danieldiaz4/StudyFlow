using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class WelcomeViewModelTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly WelcomeService _service;
    private readonly WelcomeViewModel _vm;

    public WelcomeViewModelTests()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var stats = new StudyStatsService(_database.Db, time);
        var session = new StudySessionService(_database.Db, time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance);
        var shortcuts = new KeyboardShortcutDispatcher();
        var form = new StudyPlanViewModel(_database.Db, session, stats, new FakeDialogService(), _navigation,
            new FakeHapticService(), NullLogger<StudyPlanViewModel>.Instance, shortcuts);
        _service = new WelcomeService(_database.Db, new FakePreferences(), stats);
        _vm = new WelcomeViewModel(form, _service, _navigation, shortcuts, NullLogger<WelcomeViewModel>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Next_SavesGoalAndValidTargetThenOpensSameGoal()
    {
        await _vm.NextCommand.ExecuteAsync();
        Assert.True(_vm.IsFirst);
        _vm.Form.TopicName = "Álgebra";
        _vm.Form.GoalTitle = "Matrices";
        await _vm.NextCommand.ExecuteAsync();
        Assert.True(_vm.IsWeekly);
        _vm.WeeklyMinutes = "-1";
        await _vm.NextCommand.ExecuteAsync();
        Assert.True(_vm.HasError);
        Assert.True(_vm.IsWeekly);
        _vm.WeeklyMinutes = "120";
        await _vm.NextCommand.ExecuteAsync();
        Assert.True(_vm.ShowGoal);
        Assert.False(_vm.HasError);
        Assert.Equal(120, Assert.Single(await _database.Db.GetWeeklyGoalsAsync()).Minutes);
        await _vm.NextCommand.ExecuteAsync();
        var (route, parameters) = Assert.Single(_navigation.Navigations);
        Assert.Equal($"../{StudyPlanViewModel.SessionRoute}", route);
        var goal = Assert.IsType<StudyGoal>(parameters![SessionViewModel.GoalParameter]);
        Assert.Equal(Assert.Single(await _database.Db.GetGoalsAsync()).Id, goal.Id);
    }

    [Fact]
    public async Task Skip_WithoutGoalReturnsToTodayAndDoesNotShowAgain()
    {
        await _vm.SkipCommand.ExecuteAsync();
        Assert.True(_vm.IsWeekly);
        await _vm.SkipCommand.ExecuteAsync();
        Assert.True(_vm.IsLast);
        Assert.False(_vm.ShowGoal);
        await _vm.NextCommand.ExecuteAsync();
        Assert.Equal("..", Assert.Single(_navigation.Navigations).Route);
        Assert.Empty(await _database.Db.GetGoalsAsync());
        Assert.Empty(await _database.Db.GetWeeklyGoalsAsync());
        Assert.False(await _service.ShouldShowAsync());
    }
}
