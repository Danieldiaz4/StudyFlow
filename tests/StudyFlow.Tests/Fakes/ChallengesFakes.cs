using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Maui.Networking;
using StudyFlow.Data;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>Datos de los retos (etapa 4): JSON con el contrato de la API y modelos de la app. Fechas fijas en UTC.</summary>
public static class ChallengeTestData
{
    public static readonly Uri Server = new("https://api.studyflow.test/");
    public static readonly Guid Ana = FakeApiHandler.AnaId;
    public static readonly Guid Bea = FakeApiHandler.BeaId;
    public static readonly Guid Carla = FakeApiHandler.CarlaId;

    /// <summary>Domingo 15 de noviembre de 2026, 10:00 UTC. El reloj de las pruebas usa esta hora.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Periodo del reto: del sábado 14 al sábado 21 (00:00 UTC), envíos hasta el lunes 23.</summary>
    public static readonly DateTime StartUtc = new(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime EndUtc = new(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime ClosesUtc = new(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc);

    public static readonly Guid ActiveChallenge = Guid.Parse("c0000000-0000-0000-0000-000000000001");
    public static readonly Guid OtherChallenge = Guid.Parse("c0000000-0000-0000-0000-000000000002");
    public static readonly Guid ThirdChallenge = Guid.Parse("c0000000-0000-0000-0000-000000000003");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    // ---------- JSON (respuestas de la API) ----------

    /// <summary>Elemento de <c>GET /challenges</c> (<c>ChallengeSummaryDto</c>).</summary>
    public static Dictionary<string, object?> SummaryJson(Guid id, string status = "active", string myState = "active",
        int? goal = 60, int mySeconds = 0, bool isOrganizer = false, DateTime? start = null, DateTime? end = null,
        DateTime? closes = null, bool earned = false) => new()
    {
        ["id"] = id,
        ["title"] = "Repaso de historia",
        ["status"] = status,
        ["startUtc"] = start ?? StartUtc,
        ["endUtc"] = end ?? EndUtc,
        ["submissionClosesUtc"] = closes ?? ClosesUtc,
        ["timeZoneId"] = "Europe/Madrid",
        ["myState"] = myState,
        ["myGoalMinutes"] = goal,
        ["mySeconds"] = mySeconds,
        ["activeCount"] = 2,
        ["metCount"] = 1,
        ["isOrganizer"] = isOrganizer,
        ["organizerName"] = "Ana",
        ["earnedBadge"] = earned
    };

    /// <summary>Cuerpo de <c>GET /challenges</c>.</summary>
    public static string ListJson(params Dictionary<string, object?>[] items) =>
        Json(new Dictionary<string, object?> { ["items"] = items });

    /// <summary>Cuerpo de <c>PUT /challenges/{id}/contributions/{deviceId}</c>.</summary>
    public static string ContributionsJson(int countedSeconds) =>
        Json(new Dictionary<string, object?> { ["countedSeconds"] = countedSeconds });

    // ---------- Modelos de la app ----------

    public static ChallengeSummary Summary(Guid id, ChallengeStatus status = ChallengeStatus.Active,
        ChallengeParticipantState myState = ChallengeParticipantState.Active, int? goal = 60, int mySeconds = 0,
        bool isOrganizer = false, bool earned = false) =>
        new(id, "Repaso de historia", status, new DateTimeOffset(StartUtc, TimeSpan.Zero), new DateTimeOffset(EndUtc, TimeSpan.Zero),
            new DateTimeOffset(ClosesUtc, TimeSpan.Zero), "Europe/Madrid", myState, goal, mySeconds, 2, 1, isOrganizer, "Ana", earned);

    /// <summary>Detalle con solo la propia cuenta como participante.</summary>
    public static ChallengeDetail Detail(ChallengeSummary summary, bool provisional = false, ChallengeCancelReason? cancel = null) =>
        new(summary, new DateOnly(2026, 11, 14), cancel, provisional,
            [new ChallengeParticipant(Ana, "Ana", summary.MyState, summary.MyGoalMinutes, summary.MySeconds,
                summary.HasMetMyGoal, summary.IsOrganizer, true)]);

    public static string Json(object value) => JsonSerializer.Serialize(value, Options);
}

/// <summary>
/// Conjunto de dependencias reales (<see cref="ChallengesService"/>, <see cref="Conexion"/> y <see cref="DBManager"/> sobre
/// SQLite temporal) con fakes en los bordes: red, cuenta, preferencias y reloj. Empieza con sesión de Ana y conexión.
/// </summary>
public sealed class ChallengesHarness : IAsyncDisposable
{
    public TestDatabase Database { get; } = new();
    public FakeTimeProvider Time { get; } = new(ChallengeTestData.Now);
    public FakeConnectivity Connectivity { get; } = new();
    public FakeApiHandler Handler { get; } = new();
    public FakePreferences Preferences { get; } = new();
    public FakeAuthenticatedApiCaller Caller { get; }
    public Conexion Api { get; }
    public ChallengesService Service { get; }

    public ChallengesHarness(Guid? accountId = null)
    {
        Caller = new FakeAuthenticatedApiCaller(accountId ?? ChallengeTestData.Ana);
        Api = new Conexion(new HttpClient(Handler), Connectivity, NullLogger<Conexion>.Instance, ChallengeTestData.Server);
        Service = new ChallengesService(Api, Caller, Database.Db, new PreferencesDeviceIdStore(Preferences), Time, NullLogger<ChallengesService>.Instance);
    }

    public DBManager Db => Database.Db;

    /// <summary>Número de envíos de contribuciones recibidos (PUT).</summary>
    public int PutCount => Handler.Calls.Count(c => c.Method == HttpMethod.Put);

    /// <summary>Deja de llamar a la red: las operaciones fallan sin salir del dispositivo.</summary>
    public void GoOffline() => Connectivity.NetworkAccess = NetworkAccess.None;

    /// <summary>Guarda una sesión de estudio en SQLite (sin notas ni objetivo real).</summary>
    public Task SaveSessionAsync(Guid id, DateTime startedAtUtc, int durationSeconds) =>
        Db.SaveSessionAsync(new StudySession
        {
            Id = id.ToString("D"), GoalId = "goal-test", StartedAtUtc = startedAtUtc, DurationSeconds = durationSeconds
        });

    public async ValueTask DisposeAsync()
    {
        Service.Dispose();
        await Database.DisposeAsync();
    }
}

/// <summary>
/// Identificador del dispositivo en memoria. <see cref="Stored"/> es lo que devuelve <see cref="Read"/>; <see cref="ReadError"/>
/// hace que la lectura falle. Cada <see cref="Write"/> queda anotado en <see cref="Writes"/>.
/// </summary>
public sealed class FakeDeviceIdStore : IDeviceIdStore
{
    public string? Stored { get; set; }
    public Exception? ReadError { get; set; }
    public List<string> Writes { get; } = [];

    public string? Read()
    {
        if (ReadError is not null) throw ReadError;
        return Stored;
    }

    public void Write(string value)
    {
        Writes.Add(value);
        Stored = value;
    }
}

/// <summary>
/// Sustituye a <see cref="IChallengesService"/> en los ViewModels. Cada método consume la siguiente respuesta preparada de
/// su cola; si no hay ninguna, falla la prueba con un mensaje claro.
/// </summary>
public sealed class FakeChallengesService : IChallengesService
{
    public Queue<ChallengesResult<ChallengesOverview>> OverviewResults { get; } = new();
    public int OverviewCalls { get; private set; }

    public Queue<ChallengesResult<ChallengeDetail>> DetailResults { get; } = new();
    public Queue<ChallengesResult<ChallengeDetail>> CreateResults { get; } = new();
    public List<(string Title, DateOnly StartDate, int GoalMinutes, Guid[] Invitees)> CreateCalls { get; } = [];
    public Queue<ChallengesResult<ChallengeDetail>> AcceptResults { get; } = new();
    public List<(Guid ChallengeId, int GoalMinutes)> AcceptCalls { get; } = [];

    /// <summary>Respuestas de la sincronización; vacía = éxito.</summary>
    public Queue<ChallengesResult> SyncResults { get; } = new();
    public int SyncCalls { get; private set; }

    public ChallengeStartDateRange StartDateRange { get; set; } = new(new DateOnly(2026, 11, 16), new DateOnly(2026, 12, 15));

    public event EventHandler? ContributionsSynced;

    /// <summary>Simula que una sincronización cambió los minutos (la caché ya tiene los datos nuevos).</summary>
    public void RaiseContributionsSynced() => ContributionsSynced?.Invoke(this, EventArgs.Empty);

    /// <summary>Valor de <c>forceRefresh</c> de cada llamada a <see cref="GetChallengesAsync"/>, en orden.</summary>
    public List<bool> OverviewForceRefreshCalls { get; } = [];
    /// <summary>Se invoca al entrar en <see cref="GetChallengesAsync"/>, antes de responder.</summary>
    public Action<bool>? OnOverviewCall { get; set; }

    public Task<ChallengesResult<ChallengesOverview>> GetChallengesAsync(bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        OverviewCalls++;
        OverviewForceRefreshCalls.Add(forceRefresh);
        OnOverviewCall?.Invoke(forceRefresh);
        return Task.FromResult(Next(OverviewResults, nameof(GetChallengesAsync)));
    }

    /// <summary>Lo que devuelve <see cref="GetCachedChallenges"/>; null = sin caché.</summary>
    public ChallengesOverview? CachedOverview { get; set; }

    public ChallengesOverview? GetCachedChallenges() => CachedOverview;

    /// <summary>Lo que devuelve <see cref="GetCachedChallenge"/> por reto; vacío = sin detalle en caché.</summary>
    public Dictionary<Guid, ChallengeDetail> CachedDetails { get; } = [];

    public ChallengeDetail? GetCachedChallenge(Guid challengeId) => CachedDetails.GetValueOrDefault(challengeId);

    public Task<ChallengesResult<ChallengeDetail>> GetChallengeAsync(Guid challengeId, bool forceRefresh = false,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Next(DetailResults, nameof(GetChallengeAsync)));

    public ChallengeStartDateRange GetStartDateRange() => StartDateRange;

    public Task<ChallengesResult<ChallengeDetail>> CreateChallengeAsync(string title, DateOnly startDate, int goalMinutes,
        IReadOnlyCollection<Guid> inviteeIds, CancellationToken cancellationToken = default)
    {
        CreateCalls.Add((title, startDate, goalMinutes, inviteeIds.ToArray()));
        return Task.FromResult(Next(CreateResults, nameof(CreateChallengeAsync)));
    }

    public Task<ChallengesResult<ChallengeDetail>> InviteAsync(Guid challengeId, IReadOnlyCollection<Guid> accountIds,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("No usado por estas pruebas.");

    public Queue<ChallengesResult<ChallengeDetail>> RevokeResults { get; } = new();
    public List<(Guid ChallengeId, Guid AccountId)> RevokeCalls { get; } = [];

    public Task<ChallengesResult<ChallengeDetail>> RevokeInvitationAsync(Guid challengeId, Guid accountId,
        CancellationToken cancellationToken = default)
    {
        RevokeCalls.Add((challengeId, accountId));
        return Task.FromResult(Next(RevokeResults, nameof(RevokeInvitationAsync)));
    }

    public Task<ChallengesResult<ChallengeDetail>> AcceptAsync(Guid challengeId, int goalMinutes,
        CancellationToken cancellationToken = default)
    {
        AcceptCalls.Add((challengeId, goalMinutes));
        return Task.FromResult(Next(AcceptResults, nameof(AcceptAsync)));
    }

    public Queue<ChallengesResult> DeclineResults { get; } = new();
    public List<Guid> DeclineCalls { get; } = [];

    public Task<ChallengesResult> DeclineAsync(Guid challengeId, CancellationToken cancellationToken = default)
    {
        DeclineCalls.Add(challengeId);
        return Task.FromResult(Next(DeclineResults, nameof(DeclineAsync)));
    }

    public Queue<ChallengesResult<ChallengeDetail>> UpdateGoalResults { get; } = new();
    public List<(Guid ChallengeId, int GoalMinutes)> UpdateGoalCalls { get; } = [];

    public Task<ChallengesResult<ChallengeDetail>> UpdateGoalAsync(Guid challengeId, int goalMinutes,
        CancellationToken cancellationToken = default)
    {
        UpdateGoalCalls.Add((challengeId, goalMinutes));
        return Task.FromResult(Next(UpdateGoalResults, nameof(UpdateGoalAsync)));
    }

    public Queue<ChallengesResult<ChallengeDetail>> LeaveResults { get; } = new();
    public List<Guid> LeaveCalls { get; } = [];

    public Task<ChallengesResult<ChallengeDetail>> LeaveAsync(Guid challengeId, CancellationToken cancellationToken = default)
    {
        LeaveCalls.Add(challengeId);
        return Task.FromResult(Next(LeaveResults, nameof(LeaveAsync)));
    }

    public Task<ChallengesResult> SyncContributionsAsync(CancellationToken cancellationToken = default)
    {
        SyncCalls++;
        return Task.FromResult(SyncResults.Count > 0 ? SyncResults.Dequeue() : ChallengesResult.Ok());
    }

    private static T Next<T>(Queue<T> queue, string method) =>
        queue.Count > 0 ? queue.Dequeue() : throw new InvalidOperationException($"No hay respuesta preparada para {method}.");
}
