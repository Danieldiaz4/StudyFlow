using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests;

/// <summary>Buzón de celebraciones y fusión de lotes: generaciones, fusión sin duplicados y reclamaciones tras un fallo.</summary>
public sealed class CelebrationInboxTests
{
    [Fact]
    public async Task ClaimAsync_BatchOfOtherGeneration_IsDiscarded()
    {
        var achievements = new ScriptedClaims { DataGeneration = 2 };
        achievements.Claims.Enqueue(new CelebrationBatch(1, ["first-session"]));
        var inbox = new CelebrationInbox(achievements);

        await inbox.ClaimAsync();

        Assert.Null(inbox.TakePending());
    }

    [Fact]
    public void Return_SameAchievementsTwice_MergesWithoutDuplicates()
    {
        var inbox = new CelebrationInbox(new ScriptedClaims { DataGeneration = 1 });

        inbox.Return(new CelebrationBatch(1, ["first-session", "sessions-10"]));
        inbox.Return(new CelebrationBatch(1, ["sessions-10", "days-7"]));

        var batch = inbox.TakePending();
        Assert.NotNull(batch);
        Assert.Equal(["first-session", "sessions-10", "days-7"], batch!.AchievementIds);
    }

    [Fact]
    public async Task ClaimAsync_ClaimThrows_ReleasesLockForNextClaim()
    {
        var achievements = new ScriptedClaims { DataGeneration = 1, ClaimError = new InvalidOperationException("fallo simulado") };
        var inbox = new CelebrationInbox(achievements);

        await Assert.ThrowsAsync<InvalidOperationException>(() => inbox.ClaimAsync());

        achievements.ClaimError = null;
        achievements.Claims.Enqueue(new CelebrationBatch(1, ["first-session"]));
        await inbox.ClaimAsync();

        var batch = inbox.TakePending();
        Assert.NotNull(batch);
        Assert.Equal(["first-session"], batch!.AchievementIds);
    }

    [Fact]
    public void Merge_PendingAndClaimedFromOtherGeneration_KeepsPendingInstance()
    {
        var pending = new CelebrationBatch(3, ["first-session"]);

        Assert.Same(pending, CelebrationBatch.Merge(pending, new CelebrationBatch(2, ["sessions-10"]), 3));
    }

    /// <summary>Servicio de logros con reclamaciones guionizadas: cada una devuelve el lote encolado (o vacío).</summary>
    private sealed class ScriptedClaims : IAchievementService
    {
        public int DataGeneration { get; set; }
        public Queue<CelebrationBatch> Claims { get; } = new();
        public Exception? ClaimError { get; set; }
        public TaskCompletionSource? ClaimGate { get; set; }
        public TaskCompletionSource ClaimEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ClaimCalls { get; private set; }
        public int MaxRunning { get; private set; }
        private int _running;

        public async Task<CelebrationBatch> ClaimCelebrationsAsync()
        {
            ClaimCalls++;
            _running++;
            MaxRunning = Math.Max(MaxRunning, _running);
            ClaimEntered.TrySetResult();
            try
            {
                if (ClaimGate is { } gate) await gate.Task;
                if (ClaimError is not null) throw ClaimError;
                return Claims.Count > 0 ? Claims.Dequeue() : new CelebrationBatch(DataGeneration, []);
            }
            finally { _running--; }
        }

        public Task<AchievementEvaluation> EvaluateAsync() => throw new NotSupportedException();
        public Task<AchievementProfile> GetProfileAsync() => throw new NotSupportedException();
        public Task SaveAliasAsync(string? alias, int? expectedGeneration = null) => throw new NotSupportedException();
        public Task SetFeaturedAsync(IReadOnlyList<string> achievementIds, int? expectedGeneration = null) => throw new NotSupportedException();
        public Task DeleteCustomAsync(string id) => throw new NotSupportedException();
        public void Invalidate() { }
    }
}
