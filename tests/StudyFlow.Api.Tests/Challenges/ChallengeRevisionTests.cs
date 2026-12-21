using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Correcciones de las revisiones de la etapa 4: bajas antes del inicio, rechazos de retos cancelados y la hora tomada
/// tras esperar el bloqueo del reto.
/// </summary>
public sealed class ChallengeRevisionTests : ChallengesTestBase
{
    // ---------- Baja antes del inicio ----------

    [Fact]
    public async Task LeaveChallenge_InviteeLeavesBeforeStart_Returns200LeftWithoutGroupDataThenHidden()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto, goalMinutes: 45);

        // La primera baja confirma con 200 aunque, tras ella, Beto ya no pueda leer el reto.
        var left = await LeaveAsync(beto, challenge.Id);

        Assert.Equal(challenge.Id, left.Id);
        Assert.Equal("pending", left.Status);
        Assert.Equal("left", left.MyState);
        Assert.Equal(45, left.MyGoalMinutes);
        Assert.False(left.IsOrganizer);
        // Sin datos del grupo: solo su propia fila y ningún recuento.
        var only = Assert.Single(left.Participants);
        Assert.True(only.IsMe);
        Assert.Equal("left", only.State);
        Assert.Equal(0, left.ActiveCount);
        Assert.Equal(0, left.MetCount);

        // Lecturas posteriores y la baja repetida: como un reto inexistente.
        await AssertProblemAsync(await GetRawAsync(beto, challenge.Id), HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(await LeaveRawAsync(beto, challenge.Id), HttpStatusCode.NotFound, "not_found");
        Assert.DoesNotContain((await ListAsync(beto)).Items, item => item.Id == challenge.Id);
        // Rechazar tras salir antes del inicio es inocuo (204).
        Assert.Equal(HttpStatusCode.NoContent, (await DeclineRawAsync(beto, challenge.Id)).StatusCode);

        // El organizador tampoco ve su fila ni la cuenta como activa.
        var organizerView = await GetAsync(ana, challenge.Id);
        Assert.DoesNotContain(organizerView.Participants, p => p.AccountId == beto.AccountId);
        Assert.Equal(1, organizerView.ActiveCount);
    }

    // ---------- Rechazo de un reto cancelado ----------

    [Fact]
    public async Task DeclineInvitation_ChallengeCancelledByOrganizer_Returns404AndStaysInvited()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var carla = await RegisterAsync(displayName: "Carla");
        await BecomeFriendsWithAsync(ana, beto, carla);
        var challenge = await CreateAsync(ana, beto, carla);
        await AcceptAsync(beto, challenge.Id, 60);
        await LeaveAsync(ana, challenge.Id);

        // Como aceptarla o leerla: la invitación de un reto cancelado ya no es visible y no se modifica.
        await AssertProblemAsync(await DeclineRawAsync(carla, challenge.Id), HttpStatusCode.NotFound, "not_found");

        var rows = await ParticipantRowsAsync(challenge.Id);
        Assert.Equal(ChallengeParticipantState.Invited, rows.Single(r => r.AccountId == carla.AccountId).State);
    }

    // ---------- Hora tomada tras el bloqueo ----------

    [Fact]
    public async Task AcceptInvitation_ClockCrossesStartWhileWaitingForLock_ReturnsNotFoundAndStaysInvited()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var carla = await RegisterAsync(displayName: "Carla");
        await BecomeFriendsWithAsync(ana, beto, carla);
        var challenge = await CreateAsync(ana, beto, carla);
        await AcceptAsync(beto, challenge.Id, 60);

        // Sin lecturas previas el inicio no está guardado (StartSettled = false): solo la hora decide si la aceptación
        // entra como pending. El reloj marca un segundo antes del inicio hasta que se bloquea el reto y un minuto
        // después desde entonces: una hora leída antes del bloqueo dejaría aceptar.
        var start = challenge.StartUtc.UtcDateTime;
        var watcher = new ChallengeLockWatcher();
        var clock = new LockAwareTimeProvider(watcher, start.AddSeconds(-1), start.AddMinutes(1));
        using var scope = Factory.Services.CreateScope();
        var options = new DbContextOptionsBuilder<AppDbContext>(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>())
            .AddInterceptors(watcher)
            .Options;
        await using var db = new AppDbContext(options);
        var service = CreateService(scope.ServiceProvider, db, clock);

        var result = await service.AcceptAsync(carla.AccountId, challenge.Id, 60, TestContext.Current.CancellationToken);

        Assert.Equal(ChallengesFailure.NotFound, result.Failure);
        Assert.True(clock.ReadsAfterLock >= 1);
        var rows = await ParticipantRowsAsync(challenge.Id);
        Assert.Equal(ChallengeParticipantState.Invited, rows.Single(r => r.AccountId == carla.AccountId).State);
    }

    // ---------- Baja con el inicio guardado y el reloj atrasado ----------

    [Fact]
    public async Task LeaveChallenge_StartSettledAndClockBehindStart_StoresStartAsLeftAtAndStaysVisible()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto);
        var start = challenge.StartUtc.UtcDateTime;
        MoveClockTo(start.AddMinutes(1));
        ana = await Renew(ana);
        Assert.Equal("active", (await GetAsync(ana, challenge.Id)).Status); // Guarda el inicio.

        // Otra instancia con el reloj un minuto atrasado procesa la baja de Beto.
        using var scope = Factory.Services.CreateScope();
        var service = CreateService(
            scope.ServiceProvider,
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            new FakeTimeProvider(new DateTimeOffset(start.AddMinutes(-1))));

        var result = await service.LeaveAsync(beto.AccountId, challenge.Id, TestContext.Current.CancellationToken);

        Assert.Equal(ChallengesFailure.None, result.Failure);
        Assert.Equal("left", result.Value!.MyState);
        var rows = await ParticipantRowsAsync(challenge.Id);
        Assert.Equal(start, rows.Single(r => r.AccountId == beto.AccountId).LeftAtUtc);
    }

    // ---------- Eliminación de cuenta ----------

    [Fact]
    public async Task DeleteAccount_LastActiveInStartedChallenge_CancelsWithNoActiveParticipants()
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddMinutes(1));
        ana = await Renew(ana);
        beto = await Renew(beto);
        await LeaveAsync(beto, challenge.Id);
        Assert.Equal("active", (await GetAsync(beto, challenge.Id)).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(ana.AccessToken, Password)).StatusCode);

        var after = await GetAsync(beto, challenge.Id);
        Assert.Equal("cancelled", after.Status);
        Assert.Equal("no_active_participants", after.CancelReason);
    }

    // ---------- Predicado puro ----------

    [Theory]
    [InlineData(ChallengeParticipantState.Left, false, 0, false)] // Sale justo en el inicio: cuenta como activo al arrancar.
    [InlineData(ChallengeParticipantState.Left, false, -5, true)] // Sale antes del inicio.
    [InlineData(ChallengeParticipantState.Left, true, -5, false)] // El organizador nunca cuenta como baja previa al inicio.
    public void LeftBeforeStart_VariousLeaveTimes_ReturnsExpected(
        ChallengeParticipantState state, bool isOrganizer, int? leftMinutesFromStart, bool expected)
    {
        var startUtc = new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);
        DateTime? leftAtUtc = leftMinutesFromStart is { } minutes ? startUtc.AddMinutes(minutes) : null;

        var result = ChallengeMath.LeftBeforeStart(state, isOrganizer, leftAtUtc, startUtc);

        Assert.Equal(expected, result);
    }

    private static ChallengesService CreateService(IServiceProvider services, AppDbContext db, TimeProvider clock) =>
        new(db, services.GetRequiredService<IOptions<ChallengesOptions>>(), clock, NullLogger<ChallengesService>.Instance);

    /// <summary>Detecta el UPDATE que bloquea la fila del reto (<c>SET StartSettled = StartSettled</c>).</summary>
    private sealed class ChallengeLockWatcher : DbCommandInterceptor
    {
        private int _locked;

        public bool Locked => Volatile.Read(ref _locked) == 1;

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Observe(command);
            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Observe(command);
            return ValueTask.FromResult(result);
        }

        private void Observe(DbCommand command)
        {
            if (command.CommandText.Contains("UPDATE \"Challenges\"", StringComparison.Ordinal)
                && command.CommandText.Contains("\"StartSettled\"", StringComparison.Ordinal))
            {
                Volatile.Write(ref _locked, 1);
            }
        }
    }

    /// <summary>Reloj que devuelve <c>before</c> hasta que se bloquea el reto y <c>after</c> desde entonces.</summary>
    private sealed class LockAwareTimeProvider(ChallengeLockWatcher watcher, DateTime before, DateTime after) : TimeProvider
    {
        private int _readsAfterLock;

        public int ReadsAfterLock => Volatile.Read(ref _readsAfterLock);

        public override DateTimeOffset GetUtcNow()
        {
            if (!watcher.Locked)
            {
                return new DateTimeOffset(before);
            }

            Interlocked.Increment(ref _readsAfterLock);
            return new DateTimeOffset(after);
        }
    }
}
