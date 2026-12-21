namespace StudyFlow.Api.Options;

public enum DatabaseProvider
{
    SqlServer,
    Sqlite
}

/// <summary>Configuración de la base de datos (sección <c>Database</c>).</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.SqlServer;

    /// <summary>
    /// Aplica las migraciones pendientes al arrancar. Solo se respeta en <c>Development</c> y con SQL Server;
    /// en otros entornos se ignora (con un aviso) y se migra con un script idempotente.
    /// </summary>
    public bool MigrateOnStartup { get; set; }
}
