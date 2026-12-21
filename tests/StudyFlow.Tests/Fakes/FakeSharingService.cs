using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>
/// Sustituto de <see cref="ISharingService"/> para los ViewModels de compartir. Cada llamada consume la respuesta preparada
/// de su cola (si la cola está vacía lanza, para que una llamada no prevista se vea) y queda registrada. El estado de
/// compartir usa <see cref="SharingStateResults"/> y, si está vacía, <see cref="SharingState"/>. Los eventos se lanzan a mano
/// con <see cref="RaiseSharingStateChanged"/> y <see cref="RaiseActivityChanged"/>.
/// </summary>
public sealed class FakeSharingService : ISharingService
{
    public event EventHandler? SharingStateChanged;
    public event EventHandler? ActivityChanged;

    /// <summary>Suscriptores a <see cref="SharingStateChanged"/>: comprueba que la pantalla se desuscribe.</summary>
    public int SharingStateSubscribers => SharingStateChanged?.GetInvocationList().Length ?? 0;

    /// <summary>Suscriptores a <see cref="ActivityChanged"/>.</summary>
    public int ActivitySubscribers => ActivityChanged?.GetInvocationList().Length ?? 0;

    // ----- Respuestas preparadas -----

    /// <summary>Respuestas de <see cref="GetMySharingStateAsync"/> en orden. Si está vacía se devuelve <see cref="SharingState"/>.</summary>
    public Queue<SharingResult<MySharingState>> SharingStateResults { get; } = new();

    /// <summary>Respuesta de estado cuando la cola está vacía: los logros confirmados y el servidor respondió.</summary>
    public SharingResult<MySharingState> SharingState { get; set; } = SharingResult<MySharingState>.Ok(SharingVmData.State());

    public Queue<SharingResult<ActivityPage>> FeedResults { get; } = new();

    /// <summary>Si no es null, <see cref="GetFeedAsync"/> espera a esta tarea antes de responder (carga en curso).</summary>
    public TaskCompletionSource<SharingResult<ActivityPage>>? FeedGate { get; set; }

    public Queue<SharingResult<FriendProfile>> ProfileResults { get; } = new();

    public Queue<SharingResult<ReactionSummary>> ReactResults { get; } = new();

    /// <summary>Si no es null, <see cref="ReactAsync"/> espera a esta tarea antes de responder (reacción en vuelo).</summary>
    public TaskCompletionSource<SharingResult<ReactionSummary>>? ReactGate { get; set; }

    /// <summary>Se completa al entrar en <see cref="ReactAsync"/>: el test sabe que la reacción está en vuelo.</summary>
    public TaskCompletionSource ReactStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Queue<SharingResult> ShareResults { get; } = new();
    public Queue<SharingResult> RetractAchievementResults { get; } = new();
    public Queue<SharingResult> ShareWeeklyGoalResults { get; } = new();
    public Queue<SharingResult> RetractPostResults { get; } = new();

    /// <summary>Si no es null, se ejecuta dentro de <see cref="RetractPostAsync"/> antes de devolver la respuesta preparada.</summary>
    public Action? RetractPostHook { get; set; }

    public Queue<SharingResult<IReadOnlyList<string>>> PublishShowcaseResults { get; } = new();

    // ----- Llamadas registradas -----

    public int SharingStateCalls { get; private set; }
    public List<bool> SharingStateForceRefresh { get; } = [];
    public List<string> ShareCalls { get; } = [];
    public List<string> RetractAchievementCalls { get; } = [];
    public List<(DateOnly WeekStart, int GoalMinutes)> WeeklyGoalCalls { get; } = [];
    public List<ActivityItem> RetractPostCalls { get; } = [];
    public List<string?> FeedCursors { get; } = [];
    public List<Guid> ProfileCalls { get; } = [];
    public List<(Guid PostId, ReactionType? Type)> ReactCalls { get; } = [];
    /// <summary>Vitrinas publicadas, en orden de llamada (copia de los ids).</summary>
    public List<string[]> ShowcaseCalls { get; } = [];
    public int FlushCalls { get; private set; }

    // ----- Disparadores de eventos -----

    /// <summary>Lanza <see cref="SharingStateChanged"/> desde el hilo del test.</summary>
    public void RaiseSharingStateChanged() => SharingStateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Lanza <see cref="ActivityChanged"/> desde el hilo del test.</summary>
    public void RaiseActivityChanged() => ActivityChanged?.Invoke(this, EventArgs.Empty);

    // ----- ISharingService -----

    public Task<SharingResult<MySharingState>> GetMySharingStateAsync(bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        SharingStateCalls++;
        SharingStateForceRefresh.Add(forceRefresh);
        return Task.FromResult(SharingStateResults.Count > 0 ? SharingStateResults.Dequeue() : SharingState);
    }

    public Task<SharingResult> ShareAchievementAsync(string achievementId, CancellationToken cancellationToken = default)
    {
        ShareCalls.Add(achievementId);
        return Task.FromResult(Next(ShareResults, nameof(ShareAchievementAsync)));
    }

    public Task<SharingResult> RetractAchievementAsync(string achievementId, CancellationToken cancellationToken = default)
    {
        RetractAchievementCalls.Add(achievementId);
        return Task.FromResult(Next(RetractAchievementResults, nameof(RetractAchievementAsync)));
    }

    public Task<SharingResult> ShareWeeklyGoalAsync(DateOnly weekStart, int goalMinutes, CancellationToken cancellationToken = default)
    {
        WeeklyGoalCalls.Add((weekStart, goalMinutes));
        return Task.FromResult(Next(ShareWeeklyGoalResults, nameof(ShareWeeklyGoalAsync)));
    }

    public Task<SharingResult> RetractPostAsync(ActivityItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        RetractPostCalls.Add(item);
        RetractPostHook?.Invoke();
        return Task.FromResult(Next(RetractPostResults, nameof(RetractPostAsync)));
    }

    public Task FlushOutboxAsync(CancellationToken cancellationToken = default)
    {
        FlushCalls++;
        return Task.CompletedTask;
    }

    public async Task<SharingResult<ActivityPage>> GetFeedAsync(string? cursor = null, CancellationToken cancellationToken = default)
    {
        FeedCursors.Add(cursor);
        if (FeedGate is { } gate) return await gate.Task.ConfigureAwait(false);
        return Next(FeedResults, nameof(GetFeedAsync));
    }

    public Task<SharingResult<FriendProfile>> GetFriendProfileAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        ProfileCalls.Add(accountId);
        return Task.FromResult(Next(ProfileResults, nameof(GetFriendProfileAsync)));
    }

    public async Task<SharingResult<ReactionSummary>> ReactAsync(Guid postId, ReactionType? type, CancellationToken cancellationToken = default)
    {
        ReactCalls.Add((postId, type));
        ReactStarted.TrySetResult();
        if (ReactGate is { } gate) return await gate.Task.ConfigureAwait(false);
        return Next(ReactResults, nameof(ReactAsync));
    }

    public Task<SharingResult<IReadOnlyList<string>>> PublishShowcaseAsync(IReadOnlyList<string> achievementIds,
        CancellationToken cancellationToken = default)
    {
        ShowcaseCalls.Add(achievementIds.ToArray());
        return Task.FromResult(Next(PublishShowcaseResults, nameof(PublishShowcaseAsync)));
    }

    private static T Next<T>(Queue<T> queue, string method) =>
        queue.Count > 0 ? queue.Dequeue() : throw new InvalidOperationException($"Sin respuesta preparada para {method}.");
}

/// <summary>Datos de prueba de compartir: fechas fijas en UTC y constructores de elementos con el contrato del servicio.</summary>
public static class SharingVmData
{
    /// <summary>Viernes 13 de noviembre de 2026, 10:00 UTC: el reloj de estas pruebas.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    public static readonly Guid Ana = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Bea = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Carla = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public static readonly Guid PostAna = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid PostBea = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public static readonly Guid PostCarla = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    public static readonly Guid PostBeaTen = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");

    /// <summary>Estado de compartir conocido (o no) con los logros dados.</summary>
    public static MySharingState State(bool known = true, params (string Id, AchievementShareState State)[] entries) =>
        new(entries.ToDictionary(e => e.Id, e => e.State), known);

    /// <summary>Logro de una amistad o propio, publicado <paramref name="minutesAgo"/> minutos antes de <see cref="Now"/>.</summary>
    public static ActivityItem Achievement(Guid postId, string achievementId, Guid author, string authorName,
        bool isOwn = false, ReactionSummary? reactions = null, int minutesAgo = 5) =>
        new(postId, SocialPostKind.Achievement, achievementId, null, null,
            Now.UtcDateTime.AddMinutes(-minutesAgo), Now.UtcDateTime.AddMinutes(-minutesAgo),
            author, authorName, isOwn, reactions ?? ReactionSummary.Empty);

    /// <summary>Meta semanal cumplida (solo minutos y semana).</summary>
    public static ActivityItem WeeklyGoal(Guid postId, Guid author, string authorName, int goalMinutes, bool isOwn = false) =>
        new(postId, SocialPostKind.WeeklyGoal, null, new DateOnly(2026, 11, 9), goalMinutes,
            Now.UtcDateTime, Now.UtcDateTime, author, authorName, isOwn, ReactionSummary.Empty);

    public static ActivityPage Page(string? nextCursor, params ActivityItem[] items) =>
        new(items, nextCursor, Now);

    /// <summary>Publicación de logro en un perfil de amistad.</summary>
    public static SharedPost SharedAchievement(Guid postId, string achievementId, DateTime? occurredUtc = null) =>
        new(postId, SocialPostKind.Achievement, achievementId, null, null,
            occurredUtc ?? Now.UtcDateTime, Now.UtcDateTime);

    /// <summary>Meta semanal de un perfil (no se lista en el perfil de la amistad).</summary>
    public static SharedPost SharedWeeklyGoal(Guid postId, int goalMinutes) =>
        new(postId, SocialPostKind.WeeklyGoal, null, new DateOnly(2026, 11, 9), goalMinutes, Now.UtcDateTime, Now.UtcDateTime);

    public static FriendProfile Profile(Guid accountId, string displayName, IReadOnlyList<SharedPost> showcase,
        IReadOnlyList<SharedPost> achievements) =>
        new(accountId, displayName, showcase, achievements, Now);

    public static SharingResult<T> Ok<T>(T value) => SharingResult<T>.Ok(value);

    public static SharingResult<T> Fail<T>(SharingResultStatus status, T? lastKnown = default) =>
        SharingResult<T>.From(SharingResult.Failure(status), lastKnown);
}
