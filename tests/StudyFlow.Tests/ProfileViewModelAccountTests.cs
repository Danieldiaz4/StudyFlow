using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Filas de Ajustes de Tú: resumen local de la cuenta (también cuando no se puede leer) y de los recordatorios.</summary>
public sealed class ProfileViewModelAccountTests : IAsyncDisposable
{
    // Miércoles 14/10/2026 a las 10:00.
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly AchievementService _service;
    private readonly ProfileViewModel _viewModel;

    public ProfileViewModelAccountTests()
    {
        _service = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        var reminders = new StudyReminderService(new FakeReminderPlatform(), _database.Db, new FakePreferences(), _time,
            NullLogger<StudyReminderService>.Instance);
        _viewModel = new ProfileViewModel(_service, _dialogs, _accounts, _navigation, NullLogger<ProfileViewModel>.Instance,
            reminders: reminders);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task InitializeAsync_NoAccount_ShowsOptionalSummary()
    {
        await _viewModel.InitializeAsync();

        Assert.Equal(ProfileViewModel.NoAccountSummary, _viewModel.AccountSummary);
    }

    [Fact]
    public async Task InitializeAsync_WithAccount_ShowsEmail()
    {
        _accounts.Current = new AccountInfo(FakeApiHandler.AnaId, "ana@studyflow.test", "Ana");

        await _viewModel.InitializeAsync();

        Assert.Equal("ana@studyflow.test", _viewModel.AccountSummary);
    }

    [Fact]
    public async Task InitializeAsync_AccountReadFails_LoadsProfileAndShowsUnknownSummary()
    {
        _accounts.GetCurrentError = new InvalidOperationException("almacén bloqueado");

        await _viewModel.InitializeAsync();

        Assert.Equal(ProfileViewModel.AccountUnknownSummary, _viewModel.AccountSummary);
        Assert.Equal(12, _viewModel.Items.Count);
        Assert.False(_viewModel.HasError);
        Assert.True(_viewModel.CanEdit);
    }

    private static StudyReminder Reminder(int hour, ReminderDays days = ReminderDays.All, bool enabled = true, int minute = 0) =>
        new() { MinuteOfDay = hour * 60 + minute, Days = days, IsEnabled = enabled };

    // Movido desde Hoy: la fila de Recordatorios pasó a Tú.
    [Fact]
    public async Task InitializeAsync_TwoActiveAlreadyPassedToday_RemindersSummaryShowsTomorrowAndIgnoresDisabled()
    {
        await _database.Db.SaveReminderAsync(Reminder(8));
        await _database.Db.SaveReminderAsync(Reminder(9, ReminderDays.Weekdays, minute: 30));
        await _database.Db.SaveReminderAsync(Reminder(11, enabled: false));

        await _viewModel.InitializeAsync();

        Assert.Equal("2 activos · próximo mañana a las 08:00", _viewModel.RemindersSummary);
    }
}
