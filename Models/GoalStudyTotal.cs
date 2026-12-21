namespace StudyFlow.Models;

/// <summary>Fila de <c>DBManager.GetStudiedSecondsByGoalAsync</c>: tiempo total estudiado de un objetivo.</summary>
public sealed class GoalStudyTotal
{
    public string GoalId { get; set; } = string.Empty;
    public int TotalSeconds { get; set; }
}
