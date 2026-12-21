namespace StudyFlow.Models;

public sealed record AchievementProgress(AchievementDefinition Definition, double Current, AchievementUnlock? Unlock = null)
{
    public double Target => Definition.Target;
    public double Progress => IsUnlocked ? 1 : Math.Clamp(Current / Target, 0, 1);
    public bool IsUnlocked => Unlock is not null;
}
