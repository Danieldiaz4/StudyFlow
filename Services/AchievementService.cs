using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Services;

/// <summary>Serializa evaluaciones y conserva solo progreso derivado de una revisión y zona concretas.</summary>
/// <remarks>
/// Con <c>sharing</c>, avisa de los logros no históricos recién guardados (compartir automático). De los propios
/// (<see cref="CustomAchievement"/>) no avisa nunca. El aviso
/// vuelve al momento y nunca lanza: la evaluación no espera a la red.
/// </remarks>
public sealed class AchievementService(DBManager db, TimeProvider time, AchievementEvaluator evaluator,
    ISharingSignals? sharing = null) : IAchievementService
{
    private readonly SemaphoreSlim _evaluationLock = new(1, 1);
    private AchievementEvaluation? _cache;
    private string? _zoneKey;
    private DateTime _evaluatedAtUtc;
    private DateTime _nextFutureUtc = DateTime.MaxValue;
    public int DataGeneration => db.DataGeneration;
    public void Invalidate() => Volatile.Write(ref _cache, null);

    public async Task<AchievementEvaluation> EvaluateAsync()
    {
        await _evaluationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var generation = DataGeneration;
                var state = await db.GetAchievementEvaluationStateAsync().ConfigureAwait(false);
                var zone = time.LocalTimeZone;
                var zoneKey = zone.ToSerializedString();
                var now = time.GetUtcNow().UtcDateTime;
                var cache = Volatile.Read(ref _cache);
                if (cache is not null && cache.Generation == generation && generation == DataGeneration &&
                    cache.Revision == state.DataRevision && state.ProcessedRevision == state.DataRevision &&
                    state.CatalogVersion == AchievementCatalog.Version && _zoneKey == zoneKey &&
                    now >= _evaluatedAtUtc && now < _nextFutureUtc)
                    return cache;

                var snapshot = await db.GetAchievementSnapshotAsync().ConfigureAwait(false);
                var progress = evaluator.Evaluate(snapshot, now, zone);
                var historical = snapshot.CatalogVersion < AchievementCatalog.Version;
                var candidates = progress.Where(p => p.Current >= p.Target).Select(p => new AchievementUnlock
                {
                    AchievementId = p.Definition.Id, RecognizedAtUtc = now,
                    IsHistorical = historical, CelebrationConsumed = historical
                }).ToArray();
                var custom = evaluator.EvaluateCustom(snapshot, now, zone);
                var customUnlocks = custom.Where(c => !c.Achievement.IsUnlocked && c.Current >= c.Achievement.ConditionTarget)
                    .Select(c => c.Achievement).ToArray();
                // Solo si alguien escucha y hay algo que conceder: los ya guardados antes no son «nuevos».
                var before = sharing is not null && candidates.Any(c => !c.IsHistorical)
                    ? (await db.GetAchievementUnlocksAsync().ConfigureAwait(false)).Select(u => u.AchievementId).ToHashSet(StringComparer.Ordinal)
                    : null;
                if (!await db.CommitAchievementEvaluationAsync(snapshot.Revision, snapshot.Generation, candidates,
                    customUnlocks.Select(c => c.Id).ToArray(), now).ConfigureAwait(false)) continue;
                foreach (var achievement in customUnlocks) achievement.UnlockedAtUtc = now;
                var unlocks = await db.GetAchievementUnlocksAsync().ConfigureAwait(false);
                if (before is not null) NotifyNewUnlocks(before, unlocks);
                var finalState = await db.GetAchievementEvaluationStateAsync().ConfigureAwait(false);
                if (snapshot.Generation != DataGeneration || finalState.DataRevision != snapshot.Revision) continue;
                var byId = unlocks.ToDictionary(u => u.AchievementId, StringComparer.Ordinal);
                var result = new AchievementEvaluation(snapshot.Revision, snapshot.Generation,
                    progress.Select(p => p with { Unlock = byId.GetValueOrDefault(p.Definition.Id) }).ToArray(), custom);
                _zoneKey = zoneKey;
                _evaluatedAtUtc = now;
                _nextFutureUtc = snapshot.Sessions.Where(s => s.DurationSeconds > 0 && s.StartedAtUtc > now)
                    .Select(s => s.StartedAtUtc).DefaultIfEmpty(DateTime.MaxValue).Min();
                Volatile.Write(ref _cache, result);
                return result;
            }
            throw new InvalidOperationException("Los datos están cambiando. Inténtalo de nuevo.");
        }
        finally { _evaluationLock.Release(); }
    }

    /// <summary>Avisa de los logros no históricos que no estaban antes del commit. Nunca lanza.</summary>
    private void NotifyNewUnlocks(IReadOnlySet<string> before, IReadOnlyList<AchievementUnlock> after)
    {
        var fresh = after.Where(u => !u.IsHistorical && !before.Contains(u.AchievementId)).Select(u => u.AchievementId).ToArray();
        if (fresh.Length == 0) return;
        try
        {
            sharing!.AchievementsUnlocked(fresh);
        }
        catch (Exception ex)
        {
            // ISharingSignals no debería lanzar; si lo hace, la evaluación de logros sigue igual.
            System.Diagnostics.Trace.TraceWarning("No se pudo avisar de los logros nuevos: {0}", ex);
        }
    }

    public async Task<AchievementProfile> GetProfileAsync()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var evaluation = await EvaluateAsync().ConfigureAwait(false);
            var profile = await db.GetLocalProfileAsync().ConfigureAwait(false);
            var featured = await db.GetFeaturedAchievementsAsync().ConfigureAwait(false);
            if (evaluation.Generation == DataGeneration)
                return new AchievementProfile(profile.Alias, featured.Select(f => f.AchievementId).ToArray(), evaluation);
        }
        throw new InvalidOperationException("Los datos han cambiado. Vuelve a abrir el perfil.");
    }

    public Task SaveAliasAsync(string? alias, int? expectedGeneration = null) =>
        db.SaveLocalProfileAsync(new LocalProfile { Alias = LocalProfile.NormalizeAlias(alias) }, expectedGeneration);

    public Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null)
    {
        if (achievementIds.Count > 3 || achievementIds.Distinct(StringComparer.Ordinal).Count() != achievementIds.Count ||
            achievementIds.Any(id => !AchievementCatalog.IsKnown(id)))
            throw new ArgumentException(AppResources.Achievement_FeaturedInvalid, nameof(achievementIds));
        return db.SaveFeaturedAchievementsAsync(achievementIds, expectedGeneration);
    }

    public Task DeleteCustomAsync(string id) => db.DeleteCustomAchievementAsync(id);

    public async Task<CelebrationBatch> ClaimCelebrationsAsync()
    {
        await EvaluateAsync().ConfigureAwait(false);
        return await db.ClaimAchievementCelebrationsAsync().ConfigureAwait(false);
    }
}
