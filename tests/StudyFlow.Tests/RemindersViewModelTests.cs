using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class RemindersViewModelTests : IAsyncDisposable
{
    // Miércoles 14/10/2026 a las 10:00 (la zona local del reloj falso es UTC).
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeReminderPlatform _platform = new();
    private readonly FakePreferences _preferences = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAppInfo _appInfo = new();
    private readonly StudyReminderService _service;
    private readonly RemindersViewModel _viewModel;

    public RemindersViewModelTests()
    {
        _service = CreateService(_database.Db);
        _viewModel = Create(_service);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudyReminderService CreateService(DBManager db) =>
        new(_platform, db, _preferences, _time, NullLogger<StudyReminderService>.Instance);

    private RemindersViewModel Create(StudyReminderService service) =>
        new(service, _dialogs, _appInfo, NullLogger<RemindersViewModel>.Instance);

    private static StudyReminder Reminder(int hour, ReminderDays days = ReminderDays.All, bool enabled = true, int minute = 0) =>
        new() { MinuteOfDay = hour * 60 + minute, Days = days, IsEnabled = enabled };

    private ReminderDays SelectedDays() =>
        _viewModel.DayOptions.Where(o => o.IsSelected).Aggregate(ReminderDays.None, (days, o) => days | o.Day);

    /// <summary>Simula volver de Ajustes con el permiso de alarmas exactas cambiado.</summary>
    private async Task ChangeOnTimeAsync(bool canRemindOnTime)
    {
        await _service.RescheduleAsync();
        _platform.CanRemindOnTime = canRemindOnTime;
        await _service.RefreshIfOnTimeChangedAsync();
    }

    // --- Carga ---

    [Fact]
    public async Task InitializeAsync_SavedReminders_LoadsThemSortedWithLabels()
    {
        await _database.Db.SaveReminderAsync(Reminder(20, enabled: false));
        await _database.Db.SaveReminderAsync(Reminder(8, ReminderDays.Monday | ReminderDays.Wednesday | ReminderDays.Friday, minute: 5));

        await _viewModel.InitializeAsync();

        Assert.Collection(_viewModel.Reminders,
            first =>
            {
                Assert.Equal("08:05", first.TimeLabel);
                Assert.Equal("Lun, Mié, Vie", first.DaysLabel);
                Assert.True(first.IsEnabled);
                Assert.Equal("Recordatorio a las 08:05, lunes, miércoles y viernes, activado", first.Description);
            },
            second =>
            {
                Assert.Equal("20:00", second.TimeLabel);
                Assert.Equal("Todos los días", second.DaysLabel);
                Assert.False(second.IsEnabled);
            });
        Assert.False(_viewModel.ShowEmpty);
        Assert.True(_viewModel.CanAdd);
        Assert.False(_viewModel.ShowLimitHint);
    }

    // --- Añadir y editar ---

    [Fact]
    public async Task SaveCommand_NewReminder_SavesSchedulesAndClosesEditor()
    {
        await _viewModel.InitializeAsync();
        _viewModel.AddCommand.Execute(null);
        _viewModel.EditorTime = new TimeSpan(7, 15, 0);
        _viewModel.SetDaysCommand.Execute(ReminderDays.Weekdays);

        await _viewModel.SaveCommand.ExecuteAsync();

        var item = Assert.Single(_viewModel.Reminders);
        Assert.Equal("07:15", item.TimeLabel);
        Assert.Equal("De lunes a viernes", item.DaysLabel);
        Assert.True(item.IsEnabled);
        Assert.False(_viewModel.IsEditorVisible);
        Assert.False(_viewModel.HasEditorError);
        Assert.Equal(5, _platform.Pending.Count);
        Assert.Equal([true], _platform.PermissionRequested);
    }

    [Fact]
    public async Task EditCommand_DisabledReminder_LoadsItsValuesAndSaveUpdatesAndEnablesIt()
    {
        var saved = Reminder(9, ReminderDays.Weekend, enabled: false);
        await _database.Db.SaveReminderAsync(saved);
        await _viewModel.InitializeAsync();

        _viewModel.EditCommand.Execute(_viewModel.Reminders[0]);

        Assert.True(_viewModel.IsEditorVisible);
        Assert.Equal("Editar recordatorio", _viewModel.EditorTitle);
        Assert.Equal(new TimeSpan(9, 0, 0), _viewModel.EditorTime);
        Assert.Equal(ReminderDays.Weekend, SelectedDays());

        _viewModel.EditorTime = new TimeSpan(10, 30, 0);
        _viewModel.ToggleDayCommand.Execute(_viewModel.DayOptions[0]);
        await _viewModel.SaveCommand.ExecuteAsync();

        var stored = Assert.Single(await _database.Db.GetRemindersAsync());
        Assert.Equal(saved.Id, stored.Id);
        Assert.Equal(10 * 60 + 30, stored.MinuteOfDay);
        Assert.Equal(ReminderDays.Weekend | ReminderDays.Monday, stored.Days);
        Assert.True(stored.IsEnabled);
        Assert.Equal("Lun, Sáb, Dom", Assert.Single(_viewModel.Reminders).DaysLabel);
    }

    [Fact]
    public async Task SaveCommand_NoDaysSelected_ShowsInlineErrorAndKeepsEditorOpen()
    {
        await _viewModel.InitializeAsync();
        _viewModel.AddCommand.Execute(null);
        foreach (var option in _viewModel.DayOptions) _viewModel.ToggleDayCommand.Execute(option);

        await _viewModel.SaveCommand.ExecuteAsync();

        Assert.Equal("Elige al menos un día.", _viewModel.EditorError);
        Assert.True(_viewModel.HasEditorError);
        Assert.True(_viewModel.IsEditorVisible);
        Assert.Empty(await _database.Db.GetRemindersAsync());

        _viewModel.ToggleDayCommand.Execute(_viewModel.DayOptions[2]);

        Assert.False(_viewModel.HasEditorError);
    }

    // --- Límite ---

    [Fact]
    public async Task InitializeAsync_SixReminders_DisablesAddAndShowsLimitHint()
    {
        for (var i = 0; i < StudyReminderService.MaxReminders; i++) await _database.Db.SaveReminderAsync(Reminder(8 + i));

        await _viewModel.InitializeAsync();
        _viewModel.AddCommand.Execute(null);

        Assert.False(_viewModel.CanAdd);
        Assert.False(_viewModel.AddCommand.CanExecute(null));
        Assert.True(_viewModel.ShowLimitHint);
        Assert.False(_viewModel.IsEditorVisible);
    }

    // --- Borrar ---

    [Fact]
    public async Task DeleteCommand_Confirmed_DeletesReminder()
    {
        await _database.Db.SaveReminderAsync(Reminder(8, ReminderDays.Weekdays));
        await _viewModel.InitializeAsync();

        await _viewModel.DeleteCommand.ExecuteAsync(_viewModel.Reminders[0]);

        var (title, message, accept) = Assert.Single(_dialogs.Confirmations);
        Assert.Equal("Borrar recordatorio", title);
        Assert.Equal("Se borrará el recordatorio de las 08:00 (de lunes a viernes).", message);
        Assert.Equal("Borrar", accept);
        Assert.Empty(_viewModel.Reminders);
        Assert.Empty(await _database.Db.GetRemindersAsync());
        Assert.True(_viewModel.ShowEmpty);
    }

    // --- Interruptor ---

    [Fact]
    public async Task IsEnabled_PermissionDenied_RevertsSwitchAndShowsMessage()
    {
        await _database.Db.SaveReminderAsync(Reminder(8, enabled: false));
        await _viewModel.InitializeAsync();
        _platform.NotificationsAllowed = false;
        _platform.ScheduleError = new InvalidOperationException("No se concedió permiso para enviar notificaciones.");
        var item = _viewModel.Reminders[0];

        item.IsEnabled = true;
        await _viewModel.WhenToggledAsync();

        Assert.False(item.IsEnabled);
        Assert.Equal("Recordatorio a las 08:00, todos los días, desactivado", item.Description);
        Assert.Equal("No se concedió permiso para enviar notificaciones.", _viewModel.ErrorMessage);
        Assert.False(Assert.Single(await _database.Db.GetRemindersAsync()).IsEnabled);
    }

    // --- Alarmas exactas y Windows ---

    [Fact]
    public async Task InitializeAsync_CalledTwice_SubscribesOnlyOnce()
    {
        _platform.CanRemindOnTime = false;
        await _database.Db.SaveReminderAsync(Reminder(8));
        await _viewModel.InitializeAsync();
        await _viewModel.InitializeAsync();
        var hintNotifications = 0;
        _viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RemindersViewModel.ShowOnTimeHint)) hintNotifications++; };

        await ChangeOnTimeAsync(true);

        Assert.Equal(1, hintNotifications);
    }

    // --- Revisión: permiso de notificaciones ---

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task ShowNotificationsHint_NotificationsOffWithActiveReminder_TakesPriorityOverOnTimeHint()
    {
        _platform.NotificationsAllowed = false;
        _platform.CanRemindOnTime = false;
        await _database.Db.SaveReminderAsync(Reminder(8));

        await _viewModel.InitializeAsync();

        Assert.True(_viewModel.ShowNotificationsHint);
        Assert.False(_viewModel.ShowOnTimeHint);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShowNotificationsHint_PermissionGrantedWhileActivating_HidesHint(bool save)
    {
        _platform.NotificationsAllowed = false;
        await _database.Db.SaveReminderAsync(Reminder(8, enabled: false));
        await _viewModel.InitializeAsync();
        var gate = NewGate();
        _platform.ScheduleGate = gate;

        Task pending;
        if (save)
        {
            _viewModel.AddCommand.Execute(null);
            pending = _viewModel.SaveCommand.ExecuteAsync();
        }
        else
        {
            _viewModel.Reminders[0].IsEnabled = true;
            pending = _viewModel.WhenToggledAsync();
        }
        // La persona acepta el permiso en el diálogo del sistema mientras se programa el aviso.
        _platform.NotificationsAllowed = true;
        gate.SetResult();
        await pending;

        Assert.False(_viewModel.ShowNotificationsHint);
    }

    // --- Revisión: concurrencia ---

    [Fact]
    public async Task SaveCommand_FinishesDuringAnotherLoad_QueuesReloadWithFreshData()
    {
        await _viewModel.InitializeAsync();
        _viewModel.AddCommand.Execute(null);
        var gate = NewGate();
        _platform.ScheduleGate = gate;
        var save = _viewModel.SaveCommand.ExecuteAsync();
        var load = _viewModel.InitializeAsync();
        Assert.True(_viewModel.IsBusy);

        gate.SetResult();
        await Task.WhenAll(save, load);

        Assert.False(_viewModel.IsBusy);
        Assert.Single(_viewModel.Reminders);
        Assert.False(_viewModel.ShowEmpty);
    }

    [Fact]
    public async Task IsEnabled_TwoQuickOppositeToggles_AppliesThemInOrder()
    {
        await _database.Db.SaveReminderAsync(Reminder(8));
        await _viewModel.InitializeAsync();
        var item = _viewModel.Reminders[0];

        item.IsEnabled = false;
        item.IsEnabled = true;
        await _viewModel.WhenToggledAsync();

        Assert.True(item.IsEnabled);
        Assert.True(Assert.Single(await _database.Db.GetRemindersAsync()).IsEnabled);
        // Primero se apagó (se quitan los avisos) y después se encendió (pide permiso y programa los 7).
        Assert.Equal(1, _platform.CancelCount);
        Assert.Equal([true], _platform.PermissionRequested);
        Assert.Equal(7, _platform.Pending.Count);
    }
}
