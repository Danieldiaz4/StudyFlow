using SQLite;

namespace StudyFlow.Models;

public sealed class FeaturedAchievement
{
    [PrimaryKey]
    public int Position { get; set; }
    [Indexed(Unique = true)]
    public string AchievementId { get; set; } = string.Empty;
}
