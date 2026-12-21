using StudyFlow.Models;

namespace StudyFlow.Services;

public interface IAchievementService
{
    int DataGeneration { get; }
    Task<AchievementEvaluation> EvaluateAsync();
    Task<AchievementProfile> GetProfileAsync();
    Task SaveAliasAsync(string? alias, int? expectedGeneration = null);
    Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null);
    Task<CelebrationBatch> ClaimCelebrationsAsync();
    void Invalidate();
}
