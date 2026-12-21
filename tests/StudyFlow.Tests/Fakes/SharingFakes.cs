using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>Datos y JSON con el contrato de la API de compartir (etapa 3). Fechas fijas en UTC.</summary>
public static class SharingTestData
{
    public static readonly Uri Server = new("https://api.studyflow.test/");
    public static readonly Guid Ana = FakeApiHandler.AnaId;
    public static readonly Guid Bea = FakeApiHandler.BeaId;
    public static readonly Guid Carla = FakeApiHandler.CarlaId;
    /// <summary>Viernes 13 de noviembre de 2026, 10:00 UTC. El reloj de las pruebas usa esta hora.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    /// <summary>Lunes de la semana de <see cref="Now"/>.</summary>
    public static readonly DateOnly ThisMonday = new(2026, 11, 9);
    public const string FirstSession = "first-session";
    public const string Sessions10 = "sessions-10";
    public const string Days7 = "days-7";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static Guid PostIdFor(Guid account, string achievementId) => SocialPostId.ForAchievement(account, achievementId);

    /// <summary>Publicación (<c>PostDto</c>) completa.</summary>
    public static string Post(Guid id, string kind = PostKinds.Achievement, string? achievementId = FirstSession,
        string? weekStart = null, int? goalMinutes = null) =>
        Json(Obj(("id", id), ("kind", kind), ("achievementId", achievementId), ("weekStart", weekStart),
            ("goalMinutes", goalMinutes), ("occurredAtUtc", Now.UtcDateTime), ("createdAtUtc", Now.UtcDateTime)));

    /// <summary>Respuesta de <c>GET /me/posts</c>.</summary>
    public static string PostsPage(params string[] items) => Items(items);

    /// <summary>Elemento de <c>GET /feed</c> con autor y reacciones.</summary>
    public static string FeedItem(Guid id, Guid authorId, string authorName, bool isOwn = false,
        string kind = PostKinds.Achievement, string? achievementId = FirstSession, int applause = 0, int cheer = 0,
        int fire = 0, int party = 0, string? mine = null, DateTime? occurredAtUtc = null) =>
        Json(Obj(("id", id), ("kind", kind), ("achievementId", achievementId),
            ("occurredAtUtc", occurredAtUtc ?? Now.UtcDateTime), ("createdAtUtc", occurredAtUtc ?? Now.UtcDateTime),
            ("author", Obj(("accountId", authorId), ("displayName", authorName))), ("isOwn", isOwn),
            ("reactions", Obj(("applause", applause), ("cheer", cheer), ("fire", fire), ("party", party), ("mine", mine)))));

    /// <summary>Página de <c>GET /feed</c>.</summary>
    public static string FeedPage(string? nextCursor, params string[] items) =>
        "{\"items\":[" + string.Join(",", items) + "],\"nextCursor\":" + Json(nextCursor) + "}";

    /// <summary>Resumen de reacciones (<c>ReactionSummaryDto</c>).</summary>
    public static string Reactions(int applause = 0, int cheer = 0, int fire = 0, int party = 0, string? mine = null) =>
        Json(Obj(("applause", applause), ("cheer", cheer), ("fire", fire), ("party", party), ("mine", mine)));

    /// <summary>Perfil de una amistad (<c>FriendProfileResponse</c>).</summary>
    public static string Profile(Guid accountId, string displayName, string[] showcase, string[] achievements) =>
        "{\"accountId\":" + Json(accountId) + ",\"displayName\":" + Json(displayName) + ",\"showcase\":[" +
        string.Join(",", showcase) + "],\"achievements\":[" + string.Join(",", achievements) + "]}";

    /// <summary>Respuesta de <c>PUT /me/showcase</c>.</summary>
    public static string Showcase(params string[] achievementIds) =>
        "{\"achievementIds\":" + Json(achievementIds) + "}";

    /// <summary>Ajustes de privacidad (<c>PrivacySettingsResponse</c>).</summary>
    public static string Privacy(bool acceptsFriendRequests, bool autoShareAchievements, bool autoShareWeeklyGoals) =>
        Json(Obj(("acceptsFriendRequests", acceptsFriendRequests), ("autoShareAchievements", autoShareAchievements),
            ("autoShareWeeklyGoals", autoShareWeeklyGoals)));

    private static string Items(IEnumerable<string> items) => "{\"items\":[" + string.Join(",", items) + "]}";

    /// <summary>Pares propiedad-valor sin los nulos (como <c>WhenWritingNull</c> de la API).</summary>
    private static Dictionary<string, object?> Obj(params (string Name, object? Value)[] properties)
    {
        var result = new Dictionary<string, object?>();
        foreach (var (name, value) in properties)
            if (value is not null) result[name] = value;
        return result;
    }

    private static string Json(object? value) => JsonSerializer.Serialize(value, Options);
}

/// <summary>
/// Conjunto de dependencias reales (SharingService, Conexion y DBManager sobre SQLite temporal) con fakes en los bordes:
/// red, cuenta, amistades y preferencias. Empieza con sesión de Ana, servidor configurado y conexión a Internet.
/// </summary>
public sealed class SharingHarness : IAsyncDisposable
{
    public TestDatabase Database { get; } = new();
    public FakeTimeProvider Time { get; } = new(SharingTestData.Now);
    public FakeConnectivity Connectivity { get; } = new();
    public FakeApiHandler Handler { get; } = new();
    public FakeAuthenticatedApiCaller Caller { get; }
    public FakeAccountService Accounts { get; } = new();
    public FakeFriendsService Friends { get; } = new();
    public FakePreferences Preferences { get; } = new();
    public Conexion Api { get; }
    public SharingService Service { get; }

    public SharingHarness(bool signedIn = true, bool serverConfigured = true)
    {
        var account = signedIn ? SharingTestData.Ana : (Guid?)null;
        Caller = new FakeAuthenticatedApiCaller(account);
        Accounts.Current = signedIn ? new AccountInfo(SharingTestData.Ana, "ana@studyflow.test", "Ana") : null;
        Api = new Conexion(new HttpClient(Handler), Connectivity, NullLogger<Conexion>.Instance,
            serverConfigured ? SharingTestData.Server : null);
        Service = new SharingService(Api, Caller, Accounts, Friends, Database.Db, Preferences, Time,
            NullLogger<SharingService>.Instance);
    }

    public DBManager Db => Database.Db;

    /// <summary>Registra un logro como desbloqueado (no histórico salvo que se pida lo contrario).</summary>
    public async Task UnlockAsync(string achievementId, bool historical = false)
    {
        var state = await Db.GetAchievementEvaluationStateAsync();
        var unlock = new AchievementUnlock
        {
            AchievementId = achievementId, RecognizedAtUtc = SharingTestData.Now.UtcDateTime,
            IsHistorical = historical, CelebrationConsumed = historical
        };
        var committed = await Db.CommitAchievementEvaluationAsync(state.DataRevision, Db.DataGeneration, [unlock]);
        Assert.True(committed);
    }

    /// <summary>Fila de la cola para la cuenta indicada (por defecto Ana).</summary>
    public static SocialOutboxEntry Row(Guid postId, SocialOutboxOperation operation, Guid? account = null,
        SocialPostKind kind = SocialPostKind.Achievement, string? achievementId = SharingTestData.FirstSession,
        string? weekStart = null, int? goalMinutes = null, DateTime? enqueuedAtUtc = null) => new()
    {
        PostId = postId.ToString("D"), AccountId = (account ?? SharingTestData.Ana).ToString("D"), Operation = operation,
        Kind = kind, AchievementId = achievementId, WeekStart = weekStart, GoalMinutes = goalMinutes,
        OccurredAtUtc = SharingTestData.Now.UtcDateTime, EnqueuedAtUtc = enqueuedAtUtc ?? SharingTestData.Now.UtcDateTime
    };

    /// <summary>Publicación de logro en la cola, directamente en SQLite (sin lanzar el envío).</summary>
    public Task PublishRowAsync(string achievementId = SharingTestData.FirstSession, Guid? account = null,
        DateTime? enqueuedAtUtc = null) =>
        Db.EnqueueSocialAsync(Row(SharingTestData.PostIdFor(account ?? SharingTestData.Ana, achievementId),
            SocialOutboxOperation.Publish, account, achievementId: achievementId, enqueuedAtUtc: enqueuedAtUtc));

    public Task<List<SocialOutboxEntry>> QueueAsync(Guid? account = null) =>
        Db.GetSocialOutboxAsync((account ?? SharingTestData.Ana).ToString("D"));

    /// <summary>Cierra la sesión (o la caduca) como lo haría AccountService.</summary>
    public void SignOut(AccountChangeReason reason)
    {
        Accounts.Current = null;
        Caller.SwitchAccount(null, reason);
    }

    /// <summary>Entra con <paramref name="account"/> y avisa con el motivo indicado.</summary>
    public void SignIn(Guid account, AccountChangeReason reason = AccountChangeReason.SignedIn)
    {
        Accounts.Current = new AccountInfo(account, "cuenta@studyflow.test", "Cuenta");
        Caller.SwitchAccount(account, reason);
    }

    /// <summary>Deja de llamar a la red: las operaciones quedan en la cola.</summary>
    public void GoOffline() => Connectivity.NetworkAccess = Microsoft.Maui.Networking.NetworkAccess.None;

    /// <summary>Respuestas de privacidad (<c>GetPrivacyAsync</c>) para la siguiente consulta.</summary>
    public void PrivacyAnswers(bool achievements, bool weeklyGoals) =>
        Friends.PrivacyResults.Enqueue(FriendsResult<PrivacySettings>.Ok(new PrivacySettings(true, achievements, weeklyGoals)));

    public async ValueTask DisposeAsync()
    {
        await Service.WhenIdleAsync();
        Service.Dispose();
        await Database.DisposeAsync();
    }
}

/// <summary>Registra los avisos recibidos (sin hacer nada más).</summary>
public sealed class RecordingSharingSignals : ISharingSignals
{
    public List<string[]> Unlocks { get; } = [];
    public List<StudySession> Finished { get; } = [];

    public void AchievementsUnlocked(IReadOnlyList<string> achievementIds) => Unlocks.Add(achievementIds.ToArray());

    public void StudySessionFinished(StudySession session) => Finished.Add(session);

    public void RequestFlush() { }
}

/// <summary>Un aviso que siempre lanza: el flujo de estudio y los logros no deben notarlo.</summary>
public sealed class ThrowingSharingSignals : ISharingSignals
{
    public void AchievementsUnlocked(IReadOnlyList<string> achievementIds) => throw new InvalidOperationException("Fallo simulado.");

    public void StudySessionFinished(StudySession session) => throw new InvalidOperationException("Fallo simulado.");

    public void RequestFlush() => throw new InvalidOperationException("Fallo simulado.");
}
