using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class StudyReminderServiceTests : IAsyncDisposable
{
    // Miércoles 14/10/2026 a las 10:00 (la zona local del reloj falso es UTC).
    private static readonly DateTimeOffset Start = new(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeReminderPlatform _platform = new();
    private readonly FakePreferences _preferences = new();
    private readonly StudyReminderService _service;

    public StudyReminderServiceTests() => _service = Create(_database.Db);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private StudyReminderService Create(DBManager db) =>
        new(_platform, db, _preferences, _time, NullLogger<StudyReminderService>.Instance);

    private static StudyReminder Reminder(int hour, ReminderDays days = ReminderDays.All, bool enabled = true, int minute = 0) =>
        new() { MinuteOfDay = hour * 60 + minute, Days = days, IsEnabled = enabled };

    // --- Validaciones ---

    [Theory]
    [InlineData(-1)]
    [InlineData(1440)]
    public async Task SaveAsync_MinuteOutOfRange_ThrowsArgumentOutOfRange(int minuteOfDay)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.SaveAsync(new StudyReminder { MinuteOfDay = minuteOfDay, Days = ReminderDays.All }));

        Assert.Empty(await _database.Db.GetRemindersAsync());
    }

    [Fact]
    public async Task SaveAsync_SeventhReminder_ThrowsInvalidOperation()
    {
        for (var i = 0; i < StudyReminderService.MaxReminders; i++) await _service.SaveAsync(Reminder(8 + i));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SaveAsync(Reminder(20)));

        Assert.Equal("Puedes tener hasta 6 recordatorios.", ex.Message);
        Assert.Equal(6, (await _database.Db.GetRemindersAsync()).Count);
    }

    [Fact]
    public async Task SaveAsync_EditWithSixReminders_Saves()
    {
        for (var i = 0; i < StudyReminderService.MaxReminders; i++) await _service.SaveAsync(Reminder(8 + i));
        var edited = (await _service.GetRemindersAsync())[0];
        edited.MinuteOfDay = 21 * 60;

        await _service.SaveAsync(edited);

        Assert.Contains(await _database.Db.GetRemindersAsync(), r => r.Id == edited.Id && r.MinuteOfDay == 21 * 60);
    }

    // --- Programación ---

    [Fact]
    public void Expand_EnabledReminders_OneOccurrencePerMarkedDay()
    {
        var occurrences = StudyReminderService.Expand(
        [
            Reminder(8, ReminderDays.Monday | ReminderDays.Wednesday),
            Reminder(9, ReminderDays.All, enabled: false),
            Reminder(10, ReminderDays.Sunday)
        ]);

        Assert.Equal(
        [
            new ReminderOccurrence(DayOfWeek.Monday, new TimeSpan(8, 0, 0)),
            new ReminderOccurrence(DayOfWeek.Wednesday, new TimeSpan(8, 0, 0)),
            new ReminderOccurrence(DayOfWeek.Sunday, new TimeSpan(10, 0, 0))
        ], occurrences);
    }

    [Fact]
    public void Expand_SameDayAndTime_DoesNotRepeat()
    {
        var occurrences = StudyReminderService.Expand([Reminder(8, ReminderDays.Weekdays), Reminder(8, ReminderDays.Monday)]);

        Assert.Equal(5, occurrences.Count);
    }

    [Fact]
    public async Task SaveAsync_NewActiveReminder_SchedulesWithPermissionAndSaves()
    {
        await _service.SaveAsync(Reminder(8, ReminderDays.Weekdays));

        Assert.Equal([true], _platform.PermissionRequested);
        Assert.Equal(5, _platform.Pending.Count);
        var saved = Assert.Single(await _database.Db.GetRemindersAsync());
        Assert.Equal(Start.UtcDateTime, saved.CreatedAtUtc);
    }

    [Fact]
    public async Task SaveAsync_PermissionDenied_DoesNotSaveAndThrows()
    {
        _platform.ScheduleError = new InvalidOperationException("No se concedió permiso para enviar notificaciones.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SaveAsync(Reminder(8)));

        Assert.Empty(await _database.Db.GetRemindersAsync());
    }

    [Fact]
    public async Task DeleteAsync_LastReminder_CancelsAll()
    {
        var reminder = Reminder(8);
        await _service.SaveAsync(reminder);

        await _service.DeleteAsync(reminder.Id);

        Assert.Empty(await _database.Db.GetRemindersAsync());
        Assert.Empty(_platform.Pending);
        Assert.Equal(1, _platform.CancelCount);
    }

    // --- Migración del recordatorio diario anterior ---

    [Fact]
    public async Task GetRemindersAsync_LegacyEnabled_ImportsEveryDayAndSchedulesWithoutPermission()
    {
        _preferences.Set(StudyReminderService.LegacyEnabledKey, true);
        _preferences.Set(StudyReminderService.LegacyTimeKey, "07:30:00");

        var reminder = Assert.Single(await _service.GetRemindersAsync());

        Assert.Equal(new TimeSpan(7, 30, 0), reminder.Time);
        Assert.Equal(ReminderDays.All, reminder.Days);
        Assert.True(reminder.IsEnabled);
        Assert.Equal(Start.UtcDateTime, reminder.CreatedAtUtc);
        Assert.Equal([false], _platform.PermissionRequested);
        Assert.Equal(7, _platform.Pending.Count);
        Assert.False(_preferences.ContainsKey(StudyReminderService.LegacyEnabledKey));
        Assert.False(_preferences.ContainsKey(StudyReminderService.LegacyTimeKey));
    }

    [Fact]
    public async Task GetRemindersAsync_LegacyKeysAfterImport_DoesNotDuplicate()
    {
        _preferences.Set(StudyReminderService.LegacyEnabledKey, true);
        await _service.GetRemindersAsync();
        await _service.GetRemindersAsync();
        // Simula que las claves siguieran ahí en otra ejecución: la tabla ya tiene datos.
        _preferences.Set(StudyReminderService.LegacyEnabledKey, true);

        var reminders = await Create(_database.Db).GetRemindersAsync();

        var reminder = Assert.Single(reminders);
        Assert.Equal(new TimeSpan(20, 0, 0), reminder.Time);
        Assert.False(_preferences.ContainsKey(StudyReminderService.LegacyEnabledKey));
    }

    // --- Reprogramación ---

    [Fact]
    public async Task RescheduleAsync_SavedReminders_SchedulesWithoutPermission()
    {
        await _database.Db.SaveReminderAsync(Reminder(8, ReminderDays.Weekdays));

        await _service.RescheduleAsync();

        Assert.Equal([false], _platform.PermissionRequested);
        Assert.Equal(5, _platform.Pending.Count);
    }

    [Fact]
    public async Task RefreshIfOnTimeChangedAsync_ChangedSinceSchedule_ReschedulesAndRaisesEvent()
    {
        _platform.CanRemindOnTime = false;
        await _service.SaveAsync(Reminder(8));
        var raised = 0;
        _service.CanRemindOnTimeChanged += (_, _) => raised++;
        _platform.CanRemindOnTime = true;

        await _service.RefreshIfOnTimeChangedAsync();
        await _service.RefreshIfOnTimeChangedAsync();

        Assert.Equal(2, _platform.Scheduled.Count);
        Assert.False(_platform.PermissionRequested[^1]);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void MaxReminders_EveryDay_FitsPlatformCapacity()
    {
        var capacity = StudyReminderService.MaxReminders * 7;

        Assert.True(capacity <= new UnsupportedStudyReminderPlatformService().MaxOccurrences);
        Assert.True(capacity <= _platform.MaxOccurrences);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(128)]
    [InlineData(127 | 256)]
    public async Task SaveAsync_DaysOutOfRange_ThrowsArgumentException(int days)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SaveAsync(Reminder(8, (ReminderDays)days)));

        Assert.Empty(await _database.Db.GetRemindersAsync());
    }

    [Fact]
    public async Task SaveAsync_PersistFails_RestoresPreviousOccurrencesAndThrows()
    {
        await _service.SaveAsync(Reminder(8, ReminderDays.Weekend));
        using (var connection = new SQLite.SQLiteConnection(_database.FilePath))
            connection.Execute($"CREATE TRIGGER FailInsert BEFORE INSERT ON {nameof(StudyReminder)} BEGIN SELECT RAISE(ABORT, 'fallo'); END;");

        await Assert.ThrowsAsync<SQLite.SQLiteException>(() => _service.SaveAsync(Reminder(20)));

        Assert.Equal([true, true, false], _platform.PermissionRequested);
        Assert.Equal(StudyReminderService.Expand([Reminder(8, ReminderDays.Weekend)]), _platform.Pending);
        Assert.Single(await _database.Db.GetRemindersAsync());
    }

    // --- Textos ---

    [Theory]
    [InlineData(ReminderDays.All, "Todos los días")]
    [InlineData(ReminderDays.Weekdays, "De lunes a viernes")]
    [InlineData(ReminderDays.Monday | ReminderDays.Wednesday | ReminderDays.Friday, "Lun, Mié, Vie")]
    [InlineData(ReminderDays.Thursday, "Jue")]
    public void FormatDays_Combination_ReturnsExpectedText(ReminderDays days, string expected) =>
        Assert.Equal(expected, StudyReminderService.FormatDays(days));

    // Miércoles 14/10/2026 a las 10:00 en UTC+2: comprueba que se conserva el desfase local.
    private static readonly DateTimeOffset NowLocal = new(2026, 10, 14, 10, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void GetNextOccurrence_TodayAlreadyPassed_ReturnsNextWeek()
    {
        var next = StudyReminderService.GetNextOccurrence([Reminder(8, ReminderDays.Wednesday)], NowLocal);

        Assert.Equal(new DateTimeOffset(2026, 10, 21, 8, 0, 0, TimeSpan.FromHours(2)), next);
    }

    [Fact]
    public void GetNextOccurrence_SeveralReminders_ReturnsEarliestActive()
    {
        var next = StudyReminderService.GetNextOccurrence(
            [Reminder(9, ReminderDays.Friday), Reminder(11, ReminderDays.All, enabled: false), Reminder(18, ReminderDays.Thursday)],
            NowLocal);

        Assert.Equal(new DateTimeOffset(2026, 10, 15, 18, 0, 0, TimeSpan.FromHours(2)), next);
    }
}
