using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Data;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

/// <summary>
/// Servicio de salas: una sola sesión activa, sin conexión, desfase de reloj, recuperación, salidas pendientes y las
/// regresiones de la revisión de la etapa 5 (caducidad decidida por el servidor, cierre en la última respuesta, compuerta
/// fijada al restaurar y reintento de las señales diferidas).
/// </summary>
public sealed class RoomsServiceTests : IAsyncDisposable
{
    private static readonly DateTime T0 = RoomsHarness.Origin;
    private static readonly Guid RoomId = Guid.Parse("5a000000-0000-0000-0000-000000000001");
    private const string Code = "K7P2M9QX";
    private readonly RoomsHarness _h = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    private async Task<StudyGoal> JoinAsync(string? roomJson = null)
    {
        var goal = await _h.SaveGoalAsync("Cálculo");
        _h.Handler.Reply(HttpStatusCode.OK, roomJson ?? RoomsHarness.RoomJson());
        await _h.Service.JoinAsync(Code, goal.Id, Ct);
        return goal;
    }

    // ---------- Una sola sesión activa ----------

    [Fact]
    public async Task CreateRoom_WithLocalSessionStarted_ReturnsLocalSessionActiveWithoutCallingTheApi()
    {
        var goal = await _h.SaveGoalAsync("Cálculo");
        _h.Session.SelectGoal(goal);
        await _h.Session.StartAsync();

        var result = await _h.Service.CreateRoomAsync(new RoomPlan(25, 5, 2), goal.Id, Ct);

        Assert.Equal(RoomsResultStatus.LocalSessionActive, result.Status);
        Assert.Empty(_h.Handler.Calls);
        Assert.False(_h.Gate.HasActiveRoom);
    }

    /// <summary>Regresión I2: la compuerta se fija al restaurar la sesión, sin crear el servicio de salas.</summary>
    [Fact]
    public async Task SessionRestore_WithStoredRoomRow_BlocksLocalStartWithoutRoomsService()
    {
        await using var database = new TestDatabase();
        var topic = new StudyTopic { Name = "Tema" };
        var goal = new StudyGoal { TopicId = topic.Id, Title = "Cálculo", Status = GoalStatus.PorEmpezar, EstimatedMinutes = 30 };
        await database.Db.SaveGoalAsync(goal, topic);
        await database.Db.SaveActiveRoomSessionAsync(new ActiveRoomSession
        {
            RoomId = RoomId.ToString("D"),
            AccountId = FakeApiHandler.AnaId.ToString("D"),
            GoalId = goal.Id,
            JoinedAtUtc = T0,
            RoomPlanJson = """{"studyMinutes":25,"breakMinutes":5,"blocks":2}""",
            UpdatedAtUtc = T0
        });
        var gate = new ActiveRoomGate();
        var session = new StudySessionService(database.Db, new FakeTimeProvider(new DateTimeOffset(T0)), new FakePomodoroAlertPlatform(),
            NullLogger<StudySessionService>.Instance, rooms: gate);
        var changes = 0;
        session.StateChanged += (_, _) => changes++;
        session.SelectGoal(goal);
        changes = 0;

        await session.RestoreAsync();

        Assert.True(gate.HasActiveRoom);
        Assert.True(session.IsBlockedByRoom);
        Assert.False(session.CanStart);
        Assert.True(changes > 0);
    }

    /// <summary>Riesgo (d): no se puede restaurar una copia mientras haya sala activa en este dispositivo.</summary>
    [Fact]
    public void Restore_WithActiveRoom_IsBlocked()
    {
        var gate = new ActiveRoomGate();
        gate.Set(true);
        var service = new DataBackupService(_h.Db, new FakeFileExportPlatform(), new FakeFilePicker(),
            new FakeFileSystem(Path.GetTempPath()), _h.Time,
            new StudyReminderService(new FakeReminderPlatform(), _h.Db, new FakePreferences(), _h.Time,
                NullLogger<StudyReminderService>.Instance),
            _h.Session, NullLogger<DataBackupService>.Instance, achievements: null, rooms: gate);

        Assert.Equal(DataBackupService.RoomInProgressMessage, service.RestoreBlockedMessage);
        Assert.False(service.CanRestore);
    }

    // ---------- Sin conexión, reloj y recuperación ----------

    [Fact]
    public async Task Offline_KeepsTheRoomAndTheStudyCounting()
    {
        await JoinAsync();
        _h.GoOffline();
        _h.Time.Advance(TimeSpan.FromMinutes(2));

        var result = await _h.Service.GetCurrentAsync(Ct);

        Assert.Equal(RoomsResultStatus.NoNetwork, result.Status);
        Assert.True(_h.Service.IsConnectionLost);
        Assert.True(_h.Service.HasActiveRoom);
        Assert.NotNull(await _h.Db.GetActiveRoomSessionAsync());
        Assert.Equal(TimeSpan.FromMinutes(2), _h.Service.MyStudiedTime);
    }

    [Fact]
    public async Task Clock_ClientsWithOppositeDrift_ShowTheSamePhaseWithinOneSecond()
    {
        // El servidor está en T0. Un dispositivo va 10 min atrasado y otro 10 min adelantado.
        await using var late = new RoomsHarness(clockShift: TimeSpan.FromMinutes(-10));
        await using var early = new RoomsHarness(clockShift: TimeSpan.FromMinutes(10));
        var goalLate = await late.SaveGoalAsync("A");
        var goalEarly = await early.SaveGoalAsync("B");
        late.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson());
        early.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson());
        await late.Service.JoinAsync(Code, goalLate.Id, Ct);
        await early.Service.JoinAsync(Code, goalEarly.Id, Ct);

        // Pasan 7 min 30 s de reloj real en ambos.
        late.Time.Advance(TimeSpan.FromSeconds(450));
        early.Time.Advance(TimeSpan.FromSeconds(450));

        var a = late.Service.CurrentPhase;
        var b = early.Service.CurrentPhase;
        Assert.Equal(a.Kind, b.Kind);
        Assert.Equal(a.Block, b.Block);
        Assert.True(Math.Abs((a.Remaining - b.Remaining).TotalSeconds) <= 1,
            $"Fases distintas: {a.Remaining} frente a {b.Remaining}.");
        Assert.Equal(TimeSpan.FromMinutes(25) - TimeSpan.FromSeconds(450), a.Remaining);
        // Desfase = hora del servidor − hora local: el reloj atrasado suma 10 min y el adelantado los resta.
        Assert.Equal(TimeSpan.FromMinutes(10), late.Service.ClockOffset);
        Assert.Equal(TimeSpan.FromMinutes(-10), early.Service.ClockOffset);
    }

    [Fact]
    public async Task Recover_RoomEndedWhileAway_FinishesOnceAndStoresTheStudy()
    {
        var goal = await JoinAsync();
        // Al volver (15 min después) la sala ya no está abierta (204) y su estado final dice que terminó a los 10 min.
        _h.Time.Advance(TimeSpan.FromMinutes(15));
        _h.Handler.Reply(HttpStatusCode.NoContent);
        _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(status: "ended", endReason: "organizer_ended",
            endedAt: T0.AddMinutes(10), runs: [(T0, T0.AddMinutes(10))], serverNow: T0.AddMinutes(15)));

        await _h.Service.RecoverAsync(Ct);

        Assert.False(_h.Service.HasActiveRoom);
        Assert.False(_h.Gate.HasActiveRoom);
        Assert.Null(await _h.Db.GetActiveRoomSessionAsync());
        var session = Assert.Single(await _h.Db.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal(600, session.DurationSeconds);
        Assert.Single(_h.Sharing.Finished);
    }

    /// <summary>Regresión B1: la caducidad de una sala en espera la decide el servidor, no el reloj local.</summary>
    [Fact]
    public async Task GetCurrent_LobbyRoomOlderThanSixHours_AsksTheServerAndKeepsIt()
    {
        await JoinAsync(RoomsHarness.RoomJson(status: "lobby", runs: []));
        _h.Time.Advance(TimeSpan.FromHours(7));
        _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(status: "lobby", runs: [], serverNow: T0.AddHours(7)));

        var result = await _h.Service.GetCurrentAsync(Ct);

        Assert.Equal(RoomsResultStatus.Success, result.Status);
        Assert.Null(result.Finished);
        Assert.True(_h.Service.HasActiveRoom);
        Assert.Single(_h.Handler.CallsTo("rooms/current"));
    }

    [Fact]
    public async Task GetCurrent_OfflineStartedRoomPastTheLocalLimit_FinishesAsStaleAtTheLimit()
    {
        var goal = await JoinAsync();
        _h.GoOffline();
        _h.Time.Advance(RoomLimits.StartedMaxAge + RoomLimits.OfflineExpiryMargin + TimeSpan.FromMinutes(1));

        var result = await _h.Service.GetCurrentAsync(Ct);

        Assert.Equal(RoomsResultStatus.NoNetwork, result.Status);
        Assert.Equal(RoomFinishReason.Stale, result.Finished?.Reason);
        Assert.False(_h.Service.HasActiveRoom);
        // Plan de 2 bloques de 25 min: no se cuenta más que el plan.
        var session = Assert.Single(await _h.Db.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal(50 * 60, session.DurationSeconds);
    }

    /// <summary>Regresión I1: tras una expulsión y un reinicio, el estudio se cierra en la última respuesta guardada.</summary>
    [Fact]
    public async Task Restart_NotFoundAfterRestart_UsesTheStoredLastResponse()
    {
        var goal = await JoinAsync();
        _h.Time.Advance(TimeSpan.FromMinutes(5));
        _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(serverNow: T0.AddMinutes(5)));
        await _h.Service.RefreshAsync(RoomId, Ct);

        // La app se cierra y vuelve 30 min después: la sala ya no la muestra el servidor (expulsión).
        _h.Time.Advance(TimeSpan.FromMinutes(30));
        using var restarted = new RoomsService(_h.Api, _h.Caller, _h.Db, _h.Session, new ActiveRoomGate(), _h.Time,
            NullLogger<RoomsService>.Instance);
        _h.Handler.ReplyProblem(HttpStatusCode.NotFound, "not_found");

        var result = await restarted.RefreshAsync(RoomId, Ct);

        Assert.Equal(RoomFinishReason.NotAvailable, result.Finished?.Reason);
        var session = Assert.Single(await _h.Db.GetSessionsForGoalAsync(goal.Id));
        Assert.Equal(5 * 60, session.DurationSeconds);
    }

    // ---------- Salir ----------

    [Fact]
    public async Task LeaveOnline_FinishesOnceAndSendsTheSessionToTheSharingSignals()
    {
        var goal = await JoinAsync();
        _h.Time.Advance(TimeSpan.FromMinutes(10));
        // Respuesta de salida: la sala sigue en marcha para los demás; su hora es la actual.
        _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(status: "running", serverNow: T0.AddMinutes(10)));

        var result = await _h.Service.LeaveAsync(RoomId, Ct);

        Assert.Equal(RoomsResultStatus.Success, result.Status);
        Assert.NotNull(result.Finished);
        Assert.False(_h.Service.HasActiveRoom);
        Assert.Null(await _h.Db.GetActiveRoomSessionAsync());
        Assert.Equal(600, Assert.Single(await _h.Db.GetSessionsForGoalAsync(goal.Id)).DurationSeconds);
        Assert.Single(_h.Sharing.Finished);
    }

    /// <summary>Riesgo (b): «Salir igualmente» sin red deja la salida pendiente, que se envía con red y se descarta.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingLeave_AfterLeavingOffline_IsSentWhenOnlineAndCleared(bool roomStillExists)
    {
        await JoinAsync();
        _h.GoOffline();

        var result = await _h.Service.LeaveLocallyAsync(RoomId, Ct);

        Assert.Equal(RoomsResultStatus.Success, result.Status);
        Assert.False(_h.Gate.HasActiveRoom);
        Assert.Equal(new PendingRoomLeave(RoomId, FakeApiHandler.AnaId), _h.Pending.Get());

        _h.GoOnline();
        if (roomStillExists)
        {
            _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(status: "running"));
        }
        else
        {
            _h.Handler.ReplyProblem(HttpStatusCode.NotFound, "not_found");
        }
        _h.Handler.Reply(HttpStatusCode.NoContent);
        await _h.Service.GetCurrentAsync(Ct);

        Assert.Single(_h.Handler.CallsTo($"rooms/{RoomId:D}/leave"));
        Assert.Null(_h.Pending.Get());
    }

    /// <summary>Riesgo (c): al cerrar sesión con sala activa se sale en el servidor, o queda pendiente sin red.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignOut_WithActiveRoom_LeavesOnServerOrQueuesPendingLeave(bool online)
    {
        await JoinAsync();
        if (online)
        {
            _h.Handler.Reply(HttpStatusCode.OK, RoomsHarness.RoomJson(status: "running"));
        }
        else
        {
            _h.GoOffline();
        }

        await _h.Service.BeforeSignOutAsync(FakeApiHandler.AnaId, Ct);

        Assert.False(_h.Service.HasActiveRoom);
        if (online)
        {
            Assert.Single(_h.Handler.CallsTo($"rooms/{RoomId:D}/leave"));
            Assert.Null(_h.Pending.Get());
        }
        else
        {
            Assert.Equal(new PendingRoomLeave(RoomId, FakeApiHandler.AnaId), _h.Pending.Get());
        }
    }

    /// <summary>
    /// Contraseña cambiada con un código: la sesión ya está revocada en el servidor, así que la salida queda pendiente sin
    /// llamar a la API (con el token revocado recibiría 401 y la persona esperaría al tiempo máximo).
    /// </summary>
    [Fact]
    public async Task SessionRevoked_WithActiveRoom_QueuesPendingLeaveWithoutCallingApi()
    {
        await JoinAsync();
        var callsBefore = _h.Handler.Calls.Count;

        await _h.Service.OnSessionRevokedAsync(FakeApiHandler.AnaId, Ct);

        Assert.Equal(callsBefore, _h.Handler.Calls.Count);
        Assert.False(_h.Service.HasActiveRoom);
        Assert.Equal(new PendingRoomLeave(RoomId, FakeApiHandler.AnaId), _h.Pending.Get());
    }

    /// <summary>Regresión: si crear el servicio de salas falla una vez, la siguiente señal lo vuelve a intentar.</summary>
    [Fact]
    public async Task DeferredSignals_RoomsFactoryFailsOnce_RetriesOnTheNextSignal()
    {
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var signals = new DeferredSharingSignals(() => new RecordingSharingSignals(), NullLogger<DeferredSharingSignals>.Instance,
            rooms: () =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    failed.TrySetResult();
                    throw new InvalidOperationException("Fallo al crear el servicio de salas.");
                }
                return new RecoverySignal(recovered);
            });

        signals.RequestFlush();
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        // El primer intento termina de registrar su fallo antes de pedir otro.
        await Task.Delay(50, Ct);
        signals.RequestFlush();

        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    private sealed class RecoverySignal(TaskCompletionSource signal) : IRoomSignals
    {
        public void RequestRecovery() => signal.TrySetResult();
    }
}

/// <summary>Montaje de <see cref="RoomsService"/> con BD temporal, reloj falso y HTTP falso.</summary>
internal sealed class RoomsHarness : IAsyncDisposable
{
    public static readonly DateTime Origin = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Organizer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Room = Guid.Parse("5a000000-0000-0000-0000-000000000001");

    public RoomsHarness(TimeSpan? clockShift = null)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(DateTime.SpecifyKind(Origin + (clockShift ?? TimeSpan.Zero), DateTimeKind.Utc)));
        Caller = new FakeAuthenticatedApiCaller(FakeApiHandler.AnaId);
        Api = new Conexion(new HttpClient(Handler), Connectivity, NullLogger<Conexion>.Instance, ChallengeTestData.Server);
        Session = new StudySessionService(Database.Db, Time, new FakePomodoroAlertPlatform(), NullLogger<StudySessionService>.Instance,
            sharing: Sharing, rooms: Gate);
        Service = new RoomsService(Api, Caller, Database.Db, Session, Gate, Time, NullLogger<RoomsService>.Instance, Pending);
    }

    public InMemoryPendingRoomLeaveStore Pending { get; } = new();
    public TestDatabase Database { get; } = new();
    public FakeTimeProvider Time { get; }
    public FakeConnectivity Connectivity { get; } = new();
    public FakeApiHandler Handler { get; } = new();
    public FakeAuthenticatedApiCaller Caller { get; }
    public Conexion Api { get; }
    public ActiveRoomGate Gate { get; } = new();
    public RecordingSharingSignals Sharing { get; } = new();
    public StudySessionService Session { get; }
    public RoomsService Service { get; }

    public DBManager Db => Database.Db;

    public void GoOffline() => Connectivity.NetworkAccess = Microsoft.Maui.Networking.NetworkAccess.None;

    public void GoOnline() => Connectivity.NetworkAccess = Microsoft.Maui.Networking.NetworkAccess.Internet;

    public async Task<StudyGoal> SaveGoalAsync(string title)
    {
        var topic = new StudyTopic { Name = "Tema " + title };
        var goal = new StudyGoal { TopicId = topic.Id, Title = title, Status = GoalStatus.PorEmpezar, EstimatedMinutes = 45, Priority = GoalPriority.Alta };
        await Database.Db.SaveGoalAsync(goal, topic);
        return goal;
    }

    /// <summary>Sala de la API: en marcha con un tramo abierto desde el origen, salvo que se indique otra cosa.</summary>
    public static string RoomJson(string status = "running", string? endReason = null, DateTime? endedAt = null,
        IEnumerable<(DateTime Start, DateTime? End)>? runs = null, DateTime? serverNow = null)
    {
        var runList = (runs ?? [(Origin, (DateTime?)null)])
            .Select(r => new { startUtc = r.Start, endUtc = r.End })
            .ToArray();
        var dto = new
        {
            id = Room,
            status,
            endReason,
            studyMinutes = 25,
            breakMinutes = 5,
            blocks = 2,
            createdAtUtc = Origin.AddMinutes(-5),
            startedAtUtc = Origin,
            endedAtUtc = endedAt,
            codeExpiresAtUtc = Origin.AddHours(24),
            code = (string?)null,
            isOrganizer = false,
            serverNowUtc = serverNow ?? Origin,
            runs = runList,
            phase = (object?)null,
            participants = new[]
            {
                new { accountId = Organizer, displayName = "Organizadora", isOrganizer = true, isMe = false, presence = "studying", joinedAtUtc = Origin.AddMinutes(-5) }
            }
        };
        return JsonSerializer.Serialize(dto, JsonSerializerOptions.Web);
    }

    public async ValueTask DisposeAsync()
    {
        Service.Dispose();
        await Database.DisposeAsync();
    }
}
