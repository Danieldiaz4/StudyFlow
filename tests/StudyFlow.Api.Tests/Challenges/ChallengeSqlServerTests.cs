using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Retos contra SQL Server real (migraciones, bloqueos y concurrencia). Se omiten salvo que se defina
/// <see cref="SqlServerDatabaseFixture.VariableName"/>. Todos los tests de la clase comparten una base desechable
/// (cada uno con cuentas propias) y se ejecutan en serie; cada uno tiene su propio reloj falso. Por defecto la base
/// usa <c>READ_COMMITTED_SNAPSHOT</c> como Azure SQL (ver <see cref="SqlServerDatabaseFixture.ReadCommittedSnapshot"/>).
/// </summary>
public sealed class ChallengeSqlServerTests : ChallengesTestBase, IClassFixture<SqlServerDatabaseFixture>
{
    /// <summary>
    /// Rondas por test. Una basta para las regresiones de bloqueos (sin RCSI, varias aceptaciones a la vez se
    /// interbloqueaban en cada ejecución).
    /// </summary>
    private const int Rounds = 1;

    private readonly SqlServerDatabaseFixture _database;

    public ChallengeSqlServerTests(SqlServerDatabaseFixture database)
        : base(new ApiFactory(
            settings: ChallengeSettings(),
            sqlServerConnectionString: database.IsEnabled ? database.ConnectionString : null))
    {
        _database = database;
    }

    [Fact]
    public async Task Migrations_IdempotentScriptAppliedTwice_AllAppliedAndNonePending()
    {
        SkipUnlessSqlServer();

        Assert.True(_database.ScriptBatches > 0);
        Assert.Contains(_database.DefinedMigrations, m => m.EndsWith("_SocialChallenges", StringComparison.Ordinal));
        Assert.Equal(_database.DefinedMigrations, _database.AppliedMigrations);
        Assert.Empty(_database.PendingMigrations);

        // El índice único filtrado de participantes existe tal como lo define el modelo.
        await using var connection = new SqlConnection(_database.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new SqlCommand(
            "SELECT i.is_unique, i.has_filter, d.is_read_committed_snapshot_on FROM sys.indexes i " +
            "CROSS JOIN sys.databases d WHERE i.name = 'IX_ChallengeParticipants_ChallengeId_AccountId' AND d.name = DB_NAME()",
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.True(reader.GetBoolean(0));
        Assert.True(reader.GetBoolean(1));

        // La base se configuró con el aislamiento pedido (por defecto, el de Azure SQL).
        Assert.Equal(_database.ReadCommittedSnapshot, reader.GetBoolean(2));
    }

    [Fact]
    public async Task Accept_ParallelWithInviteAtParticipantLimit_NeverExceedsSix()
    {
        SkipUnlessSqlServer();

        for (var round = 0; round < Rounds; round++)
        {
            var organizer = await RegisterAsync(displayName: "Org");
            var invitees = await RegisterManyAsync(5);
            var extra = await RegisterAsync(displayName: "Extra");
            await BecomeFriendsWithAsync(organizer, [.. invitees, extra]);
            var challenge = await CreateAsync(organizer, invitees);

            var accepts = invitees.Select(i => AcceptRawAsync(i, challenge.Id, 60)).ToList();
            var invite = InviteRawAsync(organizer, challenge.Id, extra);
            var responses = await Task.WhenAll([.. accepts, invite]);
            await AssertNoServerErrorAsync(responses);

            foreach (var accept in accepts)
            {
                Assert.Equal(HttpStatusCode.OK, (await accept).StatusCode);
            }

            await AssertProblemAsync(await invite, HttpStatusCode.Conflict, "participant_limit");

            var rows = await ParticipantRowsAsync(challenge.Id);
            Assert.Equal(6, rows.Count(r => r.State == ChallengeParticipantState.Active));
            Assert.DoesNotContain(rows, r => r.AccountId == extra.AccountId);
        }

        AssertNoExecutionRetries();
    }


    [Fact]
    public async Task Submit_SameSessionConcurrentlyFromTwoDevices_CountsOnce()
    {
        SkipUnlessSqlServer();

        for (var round = 0; round < Rounds; round++)
        {
            var (challenge, ana, _) = await StartedPairAsync();
            var start = challenge.StartUtc.UtcDateTime;
            var shared = Session(start.AddHours(1), 30);
            var other = Session(start.AddHours(2), 20);
            var firstDevice = Guid.NewGuid();
            var secondDevice = Guid.NewGuid();

            var tasks = new List<Task<HttpResponseMessage>>();
            for (var i = 0; i < 5; i++)
            {
                tasks.Add(SubmitRawAsync(ana, challenge.Id, firstDevice, shared));
                tasks.Add(SubmitRawAsync(ana, challenge.Id, secondDevice, shared, other));
            }

            var responses = await Task.WhenAll(tasks);
            await AssertNoServerErrorAsync(responses);
            foreach (var response in responses)
            {
                // Cada respuesta es la unión del participante en ese momento: nunca más de las dos sesiones.
                var counted = await ReadSuccessAsync<ChallengeContributionsDto>(response, HttpStatusCode.OK);
                Assert.InRange(counted.CountedSeconds, 1800, 1800 + 1200);
            }

            Assert.Equal(1, await CountContributionsOfSessionAsync(challenge.Id, shared.SessionId));
            Assert.Equal(1, await CountContributionsOfSessionAsync(challenge.Id, other.SessionId));
            Assert.Equal(1800 + 1200, (await GetAsync(ana, challenge.Id)).MySeconds);
        }

        AssertNoExecutionRetries();
    }

    [Fact]
    public async Task Get_ConcurrentAfterSubmissionWindow_ConsolidatesOnceWithSameResult()
    {
        SkipUnlessSqlServer();

        for (var round = 0; round < Rounds; round++)
        {
            var (challenge, ana, beto) = await StartedPairAsync(goalMinutes: 30);
            var start = challenge.StartUtc.UtcDateTime;
            await SubmitAsync(ana, challenge.Id, Guid.NewGuid(), Session(start.AddHours(1), 40));
            await SubmitAsync(beto, challenge.Id, Guid.NewGuid(), Session(start.AddHours(1), 20));

            MoveClockTo(challenge.SubmissionClosesUtc.UtcDateTime.AddMinutes(1));
            ana = await Renew(ana);
            beto = await Renew(beto);

            var details = new List<Task<HttpResponseMessage>>();
            var others = new List<Task<HttpResponseMessage>>();
            for (var i = 0; i < 4; i++)
            {
                details.Add(GetRawAsync(ana, challenge.Id));
                details.Add(GetRawAsync(beto, challenge.Id));
                others.Add(SendAsync(HttpMethod.Get, ChallengesPath, i % 2 == 0 ? ana.AccessToken : beto.AccessToken));
            }

            others.Add(SubmitRawAsync(ana, challenge.Id, Guid.NewGuid(), Session(start.AddHours(3), 30)));
            var responses = await Task.WhenAll([.. details, .. others]);
            await AssertNoServerErrorAsync(responses);

            foreach (var task in details)
            {
                var response = await task;
                var dto = await ReadSuccessAsync<ChallengeDto>(response, HttpStatusCode.OK);
                Assert.Equal("failed", dto.Status);
                Assert.False(dto.IsProvisional);
                Assert.Equal(dto.IsOrganizer ? 2400 : 1200, dto.MySeconds);
            }

            await AssertProblemAsync(await others[^1], HttpStatusCode.Conflict, "submission_closed");

            var stored = await QueryDbAsync(db => db.Challenges.AsNoTracking().SingleAsync(c => c.Id == challenge.Id));
            Assert.NotNull(stored.ConsolidatedAtUtc);
            Assert.Null(stored.CancelledAtUtc);
            Assert.False(stored.Succeeded);
            var rows = await ParticipantRowsAsync(challenge.Id);
            Assert.Equal(2400, rows.Single(r => r.AccountId == ana.AccountId).FinalSeconds);
            Assert.Equal(1200, rows.Single(r => r.AccountId == beto.AccountId).FinalSeconds);

            // Consultas posteriores no vuelven a consolidar.
            Assert.Equal("failed", (await GetAsync(ana, challenge.Id)).Status);
            var again = await QueryDbAsync(db => db.Challenges.AsNoTracking().SingleAsync(c => c.Id == challenge.Id));
            Assert.Equal(stored.ConsolidatedAtUtc, again.ConsolidatedAtUtc);
        }

        AssertNoExecutionRetries();
    }

    // ---------- Auxiliares ----------

    private void SkipUnlessSqlServer() => Assert.SkipUnless(_database.IsEnabled, _database.SkipReason);

    /// <summary>
    /// Ningún reintento de la estrategia de ejecución. Contra una base local, un reintento solo puede ser un
    /// interbloqueo (1205) que EF ocultó: la respuesta acaba bien pero tarda segundos y, con más carga, agotaría los
    /// reintentos (500). Solo se exige con <c>READ_COMMITTED_SNAPSHOT</c> (Azure SQL); sin él, las lecturas con bloqueo
    /// compartido entre retos que comparten participantes se interbloquean con las escrituras y EF las reintenta: se
    /// informa del número en la salida del test sin fallar.
    /// </summary>
    private void AssertNoExecutionRetries()
    {
        var retries = Factory.Logs.Entries
            .Where(e => e.Message.Contains("will be retried", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Message)
            .ToList();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Reintentos de EF: {retries.Count} (READ_COMMITTED_SNAPSHOT: {_database.ReadCommittedSnapshot}).");
        if (_database.ReadCommittedSnapshot)
        {
            Assert.True(retries.Count == 0, string.Join(Environment.NewLine, retries.Take(3)));
        }
    }

    private async Task<AuthResponseDto[]> RegisterManyAsync(int count)
    {
        var accounts = new AuthResponseDto[count];
        for (var i = 0; i < count; i++)
        {
            accounts[i] = await RegisterAsync(displayName: $"Persona {i + 1}");
        }

        return accounts;
    }

    /// <summary>Reto con dos participantes activos ya iniciado (reloj 3 h después del inicio).</summary>
    private async Task<(ChallengeDto Challenge, AuthResponseDto Ana, AuthResponseDto Beto)> StartedPairAsync(int goalMinutes = 30)
    {
        var ana = await RegisterAsync(displayName: "Ana");
        var beto = await RegisterAsync(displayName: "Beto");
        var challenge = await PairChallengeAsync(ana, beto, goalMinutes);
        MoveClockTo(challenge.StartUtc.UtcDateTime.AddHours(3));
        return (challenge, await Renew(ana), await Renew(beto));
    }

    /// <summary>Ninguna respuesta 5xx; el mensaje incluye los cuerpos como evidencia.</summary>
    private static async Task AssertNoServerErrorAsync(IEnumerable<HttpResponseMessage> responses)
    {
        var failures = new List<string>();
        foreach (var response in responses.Where(r => (int)r.StatusCode >= 500))
        {
            failures.Add($"{(int)response.StatusCode} {response.RequestMessage?.Method} " +
                $"{response.RequestMessage?.RequestUri?.AbsolutePath}: {await response.Content.ReadAsStringAsync()}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
