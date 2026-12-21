using System.Globalization;
using SQLite;

namespace StudyFlow.Models;

/// <summary>
/// Meta semanal vigente desde una semana (lunes local). Solo se guarda una fila por meta y semana en que cambia:
/// la meta de una semana pasada es la de la fila más reciente con <see cref="WeekStart"/> anterior o igual.
/// <see cref="Minutes"/> = 0 indica que la meta se quitó esa semana.
/// </summary>
public sealed class WeeklyGoalHistory
{
    private const string WeekFormat = "yyyy-MM-dd";

    /// <summary>«2026-10-12|global»: una fila por semana y meta.</summary>
    [PrimaryKey, MaxLength(48)]
    public string Id { get; set; } = string.Empty;
    /// <summary>Lunes local en formato «yyyy-MM-dd»: se ordena como texto y no depende de la zona horaria.</summary>
    [Indexed, MaxLength(10)]
    public string WeekStart { get; set; } = string.Empty;
    /// <summary>Id de la <see cref="WeeklyGoal"/>: «global» o el Id del tema.</summary>
    [Indexed, MaxLength(36)]
    public string GoalId { get; set; } = string.Empty;
    public int Minutes { get; set; }

    public static string WeekKey(DateTime monday) => monday.ToString(WeekFormat, CultureInfo.InvariantCulture);

    public static WeeklyGoalHistory For(DateTime monday, string goalId, int minutes)
    {
        var week = WeekKey(monday);
        return new WeeklyGoalHistory { Id = $"{week}|{goalId}", WeekStart = week, GoalId = goalId, Minutes = minutes };
    }
}
