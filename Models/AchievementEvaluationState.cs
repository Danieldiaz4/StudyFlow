using SQLite;

namespace StudyFlow.Models;

public sealed class AchievementEvaluationState
{
    [PrimaryKey]
    public int Id { get; set; } = 1;
    public int CatalogVersion { get; set; }
    public long DataRevision { get; set; }
    public long ProcessedRevision { get; set; } = -1;
}
