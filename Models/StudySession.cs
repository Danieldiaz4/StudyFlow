using System.Globalization;
using SQLite;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

[Table("StudySessions")]
public sealed class StudySession
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    [Indexed]
    public string GoalId { get; set; } = string.Empty;
    [Indexed]
    public DateTime StartedAtUtc { get; set; }
    public int DurationSeconds { get; set; }
    public string? Notes { get; set; }
    [Ignore]
    public DateTime StartedAtLocal => StartedAtUtc.ToLocalTime();
    /// <summary>«13 oct».</summary>
    [Ignore]
    public string DateLabel => StartedAtLocal.ToString(AppResources.Common_DateShortFormat, CultureInfo.CurrentCulture).TrimEnd('.');
    /// <summary>Duración legible: «25 min», «1 h 05 min», «17 h 27 min» (minutos redondeados).</summary>
    [Ignore]
    public string DurationLabel
    {
        get
        {
            var minutes = (int)Math.Round(DurationSeconds / 60d, MidpointRounding.AwayFromZero);
            return minutes < 60
                ? string.Format(CultureInfo.CurrentCulture, AppResources.StudySession_DurationMinutes, minutes)
                : string.Format(CultureInfo.CurrentCulture, AppResources.StudySession_DurationHours, minutes / 60, minutes % 60);
        }
    }
    [Ignore]
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
    /// <summary>Títulos de las tareas completadas en la sesión (tabla <c>SessionTasks</c>; los rellena <c>DBManager</c>).</summary>
    [Ignore]
    public string[] CompletedTasks { get; set; } = [];
    [Ignore]
    public bool HasCompletedTasks => CompletedTasks.Length > 0;
    /// <summary>«Hecho: joins, subconsultas».</summary>
    [Ignore]
    public string CompletedTasksLabel => HasCompletedTasks
        ? string.Format(CultureInfo.CurrentCulture, AppResources.Session_HistoryTasks, string.Join(", ", CompletedTasks))
        : string.Empty;
    /// <summary>Con tareas hechas y sin nota no hace falta decir «Sin nota».</summary>
    [Ignore]
    public bool ShowNoteLine => HasNotes || !HasCompletedTasks;
    /// <summary>Última fila del historial: cierra la tarjeta con las esquinas inferiores redondeadas.</summary>
    [Ignore]
    public bool IsLastInHistory { get; set; }
}
