namespace StudyFlow.Models;

/// <summary>
/// Fila de <c>DBManager.GetGoalsForExportAsync</c>: un objetivo con el nombre de su tema y el tiempo estudiado en
/// sus sesiones terminadas. No es una tabla.
/// </summary>
public sealed class GoalExportRow
{
    public string GoalId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>Nombre del tema, o <see langword="null"/> si el tema ya no existe.</summary>
    public string? TopicName { get; set; }
    public GoalPriority Priority { get; set; }
    public GoalStatus Status { get; set; }
    public int EstimatedMinutes { get; set; }
    /// <summary>Suma de las duraciones de sus sesiones terminadas; 0 si no tiene ninguna.</summary>
    public int StudiedSeconds { get; set; }
}
