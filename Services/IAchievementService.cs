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
    /// <summary>Borra un logro propio, pendiente o conseguido.</summary>
    Task DeleteCustomAsync(string id);
    void Invalidate();
}
