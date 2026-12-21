namespace StudyFlow.Models;

public sealed class AchievementSession
{
    public DateTime StartedAtUtc { get; set; }
    public int DurationSeconds { get; set; }
    public string? TopicId { get; set; }
}

public sealed record AchievementSnapshot(long Revision, int Generation, int CatalogVersion,
    IReadOnlyList<AchievementSession> Sessions, IReadOnlyList<WeeklyGoalHistory> Goals,
    IReadOnlyList<string> TopicIds);

public sealed record AchievementEvaluation(long Revision, int Generation, IReadOnlyList<AchievementProgress> Progress);
public sealed record AchievementProfile(string Alias, IReadOnlyList<string> FeaturedIds, AchievementEvaluation Evaluation);
public sealed record CelebrationBatch(int Generation, IReadOnlyList<string> AchievementIds)
{
    /// <summary>
    /// Une el lote recién reclamado con el que aún no se ha presentado o cerrado, sin repetir logros y conservando
    /// el orden (primero los pendientes). Un lote de otra generación de datos (copia restaurada) se descarta.
    /// </summary>
    public static CelebrationBatch? Merge(CelebrationBatch? pending, CelebrationBatch claimed, int generation)
    {
        if (pending?.Generation != generation) pending = null;
        if (claimed.Generation != generation || claimed.AchievementIds.Count == 0) return pending;
        return pending is null
            ? claimed
            : new CelebrationBatch(generation, pending.AchievementIds.Union(claimed.AchievementIds, StringComparer.Ordinal).ToArray());
    }
}
