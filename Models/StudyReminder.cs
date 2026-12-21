using SQLite;

namespace StudyFlow.Models;

/// <summary>Días de la semana en que suena un recordatorio (se guarda como entero).</summary>
[Flags]
public enum ReminderDays
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    Weekdays = Monday | Tuesday | Wednesday | Thursday | Friday,
    Weekend = Saturday | Sunday,
    All = Weekdays | Weekend
}

/// <summary>Recordatorio de estudio semanal: una hora local y los días en que suena.</summary>
[Table(nameof(StudyReminder))]
public sealed class StudyReminder
{
    [PrimaryKey, MaxLength(36)]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    /// <summary>Minutos desde medianoche (0–1439), en hora local.</summary>
    public int MinuteOfDay { get; set; }
    public ReminderDays Days { get; set; }
    public bool IsEnabled { get; set; } = true;
    /// <summary>Fecha de creación (UTC): desempata el orden de los recordatorios con la misma hora.</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Hora local del aviso; al asignarla se descartan los segundos y los días completos.</summary>
    [Ignore]
    public TimeSpan Time
    {
        get => TimeSpan.FromMinutes(MinuteOfDay);
        set => MinuteOfDay = (int)value.TotalMinutes % 1440;
    }

    public static ReminderDays DayFlag(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => ReminderDays.Monday,
        DayOfWeek.Tuesday => ReminderDays.Tuesday,
        DayOfWeek.Wednesday => ReminderDays.Wednesday,
        DayOfWeek.Thursday => ReminderDays.Thursday,
        DayOfWeek.Friday => ReminderDays.Friday,
        DayOfWeek.Saturday => ReminderDays.Saturday,
        DayOfWeek.Sunday => ReminderDays.Sunday,
        _ => ReminderDays.None
    };

    public bool IncludesDay(DayOfWeek day) => (Days & DayFlag(day)) != ReminderDays.None;
}
