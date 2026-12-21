using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class ProgressViewModelTests : IAsyncDisposable
{
    // Miércoles 14/10/2026; la semana va del lunes 12 al domingo 18.
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTime Monday = new(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDatabase _database = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly ProgressViewModel _viewModel;

    public ProgressViewModelTests() =>
        _viewModel = new ProgressViewModel(new StudyStatsService(_database.Db, new FakeTimeProvider(Now)), _database.Db, _navigation, NullLogger<ProgressViewModel>.Instance);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private Task AddSessionAsync(DateTime startUtc, int minutes) =>
        _database.Db.SaveSessionAsync(new StudySession { GoalId = "g", StartedAtUtc = startUtc, DurationSeconds = minutes * 60 });

    [Fact]
    public async Task InitializeAsync_NoSessions_ShowsEmptySummaryAndSevenFlatDays()
    {
        await _viewModel.InitializeAsync();

        Assert.Equal("0", _viewModel.WeeklyMinutes);
        Assert.Equal("Registra una sesión para empezar a ver tu progreso.", _viewModel.WeeklySummary);
        Assert.Equal(7, _viewModel.WeekDays.Count);
        Assert.All(_viewModel.WeekDays, day => Assert.Equal(ProgressViewModel.MinBarHeight, day.BarHeight));
    }

    [Fact]
    public async Task InitializeAsync_SessionsInAndOutOfWeek_CountsOnlyCurrentWeek()
    {
        await AddSessionAsync(Monday.AddHours(9), 30);
        await AddSessionAsync(Monday.AddDays(2).AddHours(8), 15);
        await AddSessionAsync(Monday.AddDays(-1).AddHours(20), 60);
        await AddSessionAsync(Monday.AddDays(7), 60);

        await _viewModel.InitializeAsync();

        Assert.Equal("45", _viewModel.WeeklyMinutes);
        Assert.Equal("2", _viewModel.WeeklySessions);
        Assert.Equal("45 min de estudio", _viewModel.WeeklySummary);
    }

    [Fact]
    public async Task InitializeAsync_SessionsOnSomeDays_ScalesBarsAndMarksToday()
    {
        await AddSessionAsync(Monday.AddHours(9), 40);
        await AddSessionAsync(Monday.AddDays(2).AddHours(8), 20);

        await _viewModel.InitializeAsync();

        var days = _viewModel.WeekDays;
        Assert.Equal(Enumerable.Range(0, 7), days.Select(d => d.ColumnIndex));
        Assert.Equal(160, days[0].BarHeight);
        Assert.Equal(80, days[2].BarHeight);
        Assert.Equal(ProgressViewModel.MinBarHeight, days[1].BarHeight);
        Assert.Equal([true, false, true, false, false, false, false], days.Select(d => d.HasActivity));
        Assert.True(Assert.Single(days, d => d.IsToday).Date == Monday.AddDays(2));
        Assert.False(_viewModel.HasDailyGoalLine);
    }

    [Fact]
    public async Task InitializeAsync_GlobalWeeklyGoal_DrawsDailyGoalLineAndScalesBarsToIt()
    {
        // 700 min a la semana → 100 al día: la escala llega a la meta aunque ningún día la alcance.
        await AddSessionAsync(Monday.AddHours(9), 50);
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 700 }, Monday);

        await _viewModel.InitializeAsync();

        Assert.True(_viewModel.HasDailyGoalLine);
        Assert.Equal(ProgressViewModel.MaxBarHeight, _viewModel.DailyGoalLineHeight!.Value);
        Assert.Equal(ProgressViewModel.MaxBarHeight / 2, _viewModel.WeekDays[0].BarHeight);
        Assert.Contains(_viewModel.DailyGoalLabel, _viewModel.ChartDescription);
    }

    [Fact]
    public async Task InitializeAsync_GoalsWithStatuses_CountsPendingGoals()
    {
        await _database.Db.SaveGoalAsync(new StudyGoal { Status = GoalStatus.EnProgreso });
        await _database.Db.SaveGoalAsync(new StudyGoal { Status = GoalStatus.Completado });

        await _viewModel.InitializeAsync();

        Assert.Equal("1", _viewModel.PendingGoals);
    }

    [Fact]
    public async Task InitializeAsync_GlobalWeeklyGoal_ShowsProgressOfThisWeek()
    {
        await AddSessionAsync(Monday.AddHours(9), 30);
        await AddSessionAsync(Monday.AddDays(-1).AddHours(9), 60);
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Minutes = 120 }, Monday);

        await _viewModel.InitializeAsync();

        var goal = Assert.Single(_viewModel.WeeklyGoals);
        Assert.True(_viewModel.HasWeeklyGoals);
        Assert.False(_viewModel.ShowWeeklyGoalsHint);
        Assert.Equal("30 / 120 min", goal.ProgressLabel);
        Assert.Equal("Faltan 1 h 30 min", goal.RemainingLabel);
    }

    [Fact]
    public async Task InitializeAsync_LoadCrossesSundayMidnight_TopicGoalsUseWeekOfStats()
    {
        // El reloj marca el domingo 18 al calcular las estadísticas y ya es lunes 19 en cualquier lectura posterior.
        var sunday = new DateTimeOffset(2026, 10, 18, 23, 59, 59, TimeSpan.Zero);
        var clock = new SteppingTimeProvider(sunday, sunday.AddSeconds(2));
        var viewModel = new ProgressViewModel(new StudyStatsService(_database.Db, clock), _database.Db, _navigation, NullLogger<ProgressViewModel>.Instance);
        var topic = new StudyTopic { Name = "C#" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "LINQ" };
        await _database.Db.SaveGoalAsync(goal, topic);
        await _database.Db.SaveSessionAsync(new StudySession { GoalId = goal.Id, StartedAtUtc = Monday.AddDays(6).AddHours(20), DurationSeconds = 30 * 60 });
        await _database.Db.SaveWeeklyGoalAsync(new WeeklyGoal { Id = WeeklyGoal.IdFor(topic.Id), Minutes = 60 }, Monday);

        await viewModel.InitializeAsync();

        Assert.Equal("Semana del 12 al 18 de octubre", viewModel.WeekRange);
        var weeklyGoal = Assert.Single(viewModel.WeeklyGoals);
        Assert.Equal("30 / 60 min", weeklyGoal.ProgressLabel);
        // La pantalla dice «Esta semana»: las metas tampoco van en pasado.
        Assert.Equal("Esta semana", viewModel.WeekTitle);
        Assert.False(weeklyGoal.IsPastWeek);
        Assert.Equal("Faltan 30 min", weeklyGoal.RemainingLabel);
    }

    // --- Tendencias: navegación entre semanas ---

    [Fact]
    public async Task PreviousWeekCommand_SessionsInPastWeeks_LoadsEachWeekUntilTheFirstSession()
    {
        await AddSessionAsync(Monday.AddDays(-14).AddHours(9), 20);
        await AddSessionAsync(Monday.AddDays(-7).AddHours(9), 30);
        await AddSessionAsync(Monday.AddHours(9), 45);
        await _viewModel.InitializeAsync();
        Assert.Equal("15 min más que la semana anterior hasta el miércoles (+50 %)", _viewModel.WeekComparison);
        Assert.True(_viewModel.CanGoPrevious);

        await _viewModel.PreviousWeekCommand.ExecuteAsync();

        Assert.Equal("Semana pasada", _viewModel.WeekTitle);
        Assert.Equal("Semana del 5 al 11 de octubre", _viewModel.WeekRange);
        Assert.Equal("30", _viewModel.WeeklyMinutes);
        Assert.Equal("10 min más que la semana anterior (+50 %)", _viewModel.WeekComparison);
        Assert.True(_viewModel.CanGoNext);
        Assert.All(_viewModel.WeekDays, d => Assert.True(d.IsPast));

        await _viewModel.PreviousWeekCommand.ExecuteAsync();

        Assert.Equal("Hace 2 semanas", _viewModel.WeekTitle);
        Assert.Equal("La semana anterior no hubo estudio", _viewModel.WeekComparison);
        Assert.False(_viewModel.CanGoPrevious);
        await _viewModel.PreviousWeekCommand.ExecuteAsync(); // No pasa de la primera semana.
        Assert.Equal("Hace 2 semanas", _viewModel.WeekTitle);

        await _viewModel.NextWeekCommand.ExecuteAsync();
        await _viewModel.NextWeekCommand.ExecuteAsync();

        Assert.True(_viewModel.IsCurrentWeek);
        Assert.False(_viewModel.CanGoNext);
        Assert.Equal("45", _viewModel.WeeklyMinutes);
    }

    [Fact]
    public async Task InitializeAsync_NewWeekStartedWhileOnCurrentWeek_FollowsTheNewWeek()
    {
        var clock = new FakeTimeProvider(Now);
        var viewModel = new ProgressViewModel(new StudyStatsService(_database.Db, clock), _database.Db, _navigation, NullLogger<ProgressViewModel>.Instance);
        await AddSessionAsync(Monday.AddHours(9), 30);
        await viewModel.InitializeAsync();

        clock.Advance(TimeSpan.FromDays(7));
        await viewModel.InitializeAsync();

        Assert.Equal("Semana del 19 al 25 de octubre", viewModel.WeekRange);
        Assert.True(viewModel.IsCurrentWeek);
        Assert.True(viewModel.CanGoPrevious);
    }

    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(30, 0, "La semana anterior no hubo estudio")]
    [InlineData(90, 60, "30 min más que la semana anterior (+50 %)")]
    [InlineData(0, 120, "2 h menos que la semana anterior (−100 %)")]
    public void FormatComparison_Minutes_DescribesDifference(int minutes, int previousMinutes, string expected) =>
        Assert.Equal(expected, ProgressViewModel.FormatComparison(minutes * 60, previousMinutes * 60));

    [Fact]
    public async Task InitializeAsync_CurrentWeek_ComparesWithPreviousWeekUntilTheSameDay()
    {
        await AddSessionAsync(Monday.AddDays(-7).AddHours(9), 20); // Lunes anterior: cuenta.
        await AddSessionAsync(Monday.AddDays(-5).AddHours(23), 10); // Miércoles anterior por la noche: cuenta.
        await AddSessionAsync(Monday.AddDays(-4).AddHours(9), 60); // Jueves anterior: aún no toca.
        await AddSessionAsync(Monday.AddHours(9), 15);

        await _viewModel.InitializeAsync();

        Assert.Equal("15 min menos que la semana anterior hasta el miércoles (−50 %)", _viewModel.WeekComparison);
        Assert.Equal("15 minutos menos que la semana anterior hasta el miércoles, un 50 % menos", _viewModel.WeekComparisonDescription);

        await _viewModel.PreviousWeekCommand.ExecuteAsync();

        // Una semana pasada ya está completa: se compara entera.
        Assert.Equal("La semana anterior no hubo estudio", _viewModel.WeekComparison);
    }

    /// <summary>Reloj que devuelve cada instante una vez y se queda en el último (zona UTC).</summary>
    private sealed class SteppingTimeProvider(params DateTimeOffset[] instants) : TimeProvider
    {
        private int _calls;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => instants[Math.Min(_calls++, instants.Length - 1)];
    }
}
