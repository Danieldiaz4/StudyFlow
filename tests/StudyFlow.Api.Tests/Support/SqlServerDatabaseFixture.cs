using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base SQL Server desechable para los tests de integración opcionales. Solo se activa con la variable de entorno
/// <see cref="VariableName"/>: <c>1</c>, <c>true</c> o <c>localdb</c> usan <c>(localdb)\MSSQLLocalDB</c>; cualquier
/// otro valor se toma como cadena de conexión al servidor (su base de datos se ignora). Sin la variable, los tests
/// que la usan se omiten. Crea una base con nombre único, aplica dos veces el script idempotente de migraciones y
/// después <c>MigrateAsync</c> (que no debe encontrar nada pendiente), y la borra al terminar.
/// </summary>
public sealed partial class SqlServerDatabaseFixture : IAsyncLifetime
{
    public const string VariableName = "STUDYFLOW_SQLSERVER_TESTS";

    public const string RcsiVariableName = "STUDYFLOW_SQLSERVER_RCSI";

    private const string LocalDbServer = @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True";

    private string? _masterConnectionString;

    /// <summary><c>true</c> si la variable de entorno está definida (los tests deben ejecutarse).</summary>
    public bool IsEnabled { get; } = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VariableName));

    public string SkipReason => $"Tests de SQL Server omitidos: define {VariableName}=1 (LocalDB) o una cadena de conexión.";

    /// <summary>Cadena de conexión a la base desechable (vacía si no está habilitada).</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    public string DatabaseName { get; } = $"StudyFlowChallengesCheck_{Guid.NewGuid():N}";

    /// <summary>
    /// <c>READ_COMMITTED_SNAPSHOT</c> de la base desechable. Por defecto activado, como en Azure SQL Database (el destino
    /// del despliegue); <see cref="RcsiVariableName"/>=<c>0</c> lo desactiva para probar el comportamiento de SQL Server
    /// por defecto (LocalDB, <c>StudyFlowDev</c>), con lecturas que esperan a los bloqueos de escritura.
    /// </summary>
    public bool ReadCommittedSnapshot { get; } = Environment.GetEnvironmentVariable(RcsiVariableName)?.Trim() != "0";

    /// <summary>Migraciones definidas en el ensamblado de la API.</summary>
    public IReadOnlyList<string> DefinedMigrations { get; private set; } = [];

    /// <summary>Migraciones registradas en la base tras aplicar el script dos veces y <c>MigrateAsync</c>.</summary>
    public IReadOnlyList<string> AppliedMigrations { get; private set; } = [];

    /// <summary>Migraciones pendientes tras todo lo anterior (debe estar vacía).</summary>
    public IReadOnlyList<string> PendingMigrations { get; private set; } = [];

    /// <summary>Lotes ejecutados en cada pasada del script idempotente.</summary>
    public int ScriptBatches { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (!IsEnabled)
        {
            return;
        }

        var value = Environment.GetEnvironmentVariable(VariableName)!.Trim();
        var server = value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Equals("localdb", StringComparison.OrdinalIgnoreCase)
            ? LocalDbServer
            : value;

        _masterConnectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString;
        ConnectionString = new SqlConnectionStringBuilder(server) { InitialCatalog = DatabaseName }.ConnectionString;

        await ExecuteOnMasterAsync($"CREATE DATABASE [{DatabaseName}]");
        if (ReadCommittedSnapshot)
        {
            await ExecuteOnMasterAsync($"ALTER DATABASE [{DatabaseName}] SET READ_COMMITTED_SNAPSHOT ON");
        }

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options;
        await using var db = new AppDbContext(options);
        var script = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        var batches = GoSeparator().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)).ToList();
        ScriptBatches = batches.Count;

        // Dos pasadas: la segunda debe ser inocua (idempotencia del script de despliegue).
        for (var pass = 0; pass < 2; pass++)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            foreach (var batch in batches)
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync();
            }
        }

        await db.Database.MigrateAsync();

        DefinedMigrations = db.Database.GetMigrations().ToList();
        AppliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        PendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToList();
    }

    public async ValueTask DisposeAsync()
    {
        if (_masterConnectionString is null)
        {
            return;
        }

        SqlConnection.ClearAllPools();
        await ExecuteOnMasterAsync(
            $"IF DB_ID(N'{DatabaseName}') IS NOT NULL BEGIN " +
            $"ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END");
    }

    private async Task ExecuteOnMasterAsync(string sql)
    {
        await using var connection = new SqlConnection(_masterConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();
}
