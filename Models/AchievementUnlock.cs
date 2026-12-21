using SQLite;

namespace StudyFlow.Models;

public sealed class AchievementUnlock
{
    [PrimaryKey]
    public string AchievementId { get; set; } = string.Empty;
    private DateTime _recognizedAtUtc;
    public DateTime RecognizedAtUtc
    {
        get => _recognizedAtUtc;
        set => _recognizedAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
    public bool IsHistorical { get; set; }
    public bool CelebrationConsumed { get; set; }
}
