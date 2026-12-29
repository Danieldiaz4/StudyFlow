using System.Globalization;
using SQLite;

namespace StudyFlow.Models;

/// <summary>
/// Rato de estudio planificado: un objetivo, un día y unos minutos, sin hora. Si está hecho no se guarda: se calcula con
/// las sesiones de ese día (<c>WeekPlanService.Fill</c>).
/// </summary>
[Table("StudyBlocks")]
public sealed class StudyBlock
{
    public const int MaxMinutes = 480;
    /// <summary>Bloques que se pueden añadir a un mismo día.</summary>
    public const int MaxPerDay = 12;

    private const string DayFormat = "yyyy-MM-dd";

    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    [Indexed]
    public string GoalId { get; set; } = string.Empty;
    /// <summary>Fecha local en formato «yyyy-MM-dd»: se ordena como texto y no depende de la zona horaria.</summary>
    [Indexed, MaxLength(10)]
    public string Day { get; set; } = string.Empty;
    public int Minutes { get; set; }
    /// <summary>El día ya pasó y se ofreció moverlo o quitarlo: no se vuelve a preguntar.</summary>
    public bool IsReviewed { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    [Ignore]
    public DateTime Date
    {
        get => DateTime.ParseExact(Day, DayFormat, CultureInfo.InvariantCulture);
        set => Day = DayKey(value);
    }

    public static string DayKey(DateTime date) => date.ToString(DayFormat, CultureInfo.InvariantCulture);
}

/// <summary>Una sesión para contar lo estudiado por día y objetivo, sin la nota.</summary>
public sealed class GoalSessionTime
{
    public string GoalId { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public int DurationSeconds { get; set; }
}
