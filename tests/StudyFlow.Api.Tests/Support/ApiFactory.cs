using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Host de pruebas de la API. Cada instancia tiene su propia base de datos SQLite en memoria
/// (con una conexión abierta durante toda la vida de la instancia), su propio reloj falso y
/// configuración en memoria. No hay estado compartido entre instancias.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    /// <summary>Clave JWT solo de pruebas (más de 32 bytes).</summary>
    public const string SigningKey = "clave-de-pruebas-studyflow-con-mas-de-32-bytes";

    public const string Issuer = "studyflow-api";
    public const string Audience = "studyflow-app";

    private readonly string _environment;
    private readonly Dictionary<string, string?> _settings;
    private readonly SqliteConnection? _keepDatabaseAlive;
    private readonly bool _usesSqlServer;

    /// <param name="environment">Nombre del entorno. Por defecto <c>Development</c> (sin redirección HTTPS).</param>
    /// <param name="signingKey">Clave JWT; <c>null</c> o vacía simula la configuración ausente.</param>
    /// <param name="authPermitLimit">Límite de <c>login</c>/<c>register</c> por ventana; alto salvo en los tests de rate limit.</param>
    /// <param name="sessionPermitLimit">Límite de <c>refresh</c>/<c>logout</c> por ventana; alto salvo en los tests de su cubo.</param>
    /// <param name="settings">Ajustes adicionales; se aplican al final y sustituyen a los anteriores.</param>
    /// <param name="omitForwardedHeadersEnabled">Si es <c>true</c>, no define <c>ForwardedHeaders:Enabled</c>
    /// (la decisión la toma <see cref="ForwardedHeadersSettings.Resolve"/>). Por defecto se fija a <c>false</c>.</param>
    /// <param name="sqlServerConnectionString">Si se indica, la API usa SQL Server con esa base, ya migrada por el
    /// llamador (ver <see cref="SqlServerDatabaseFixture"/>), en lugar de SQLite en memoria.</param>
    public ApiFactory(
        string environment = "Development",
        string? signingKey = SigningKey,
        int authPermitLimit = 100_000,
        int sessionPermitLimit = 100_000,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool omitForwardedHeadersEnabled = false,
        string? sqlServerConnectionString = null)
    {
        _environment = environment;
        _usesSqlServer = sqlServerConnectionString is not null;

        if (sqlServerConnectionString is not null)
        {
            ConnectionString = sqlServerConnectionString;
        }
        else
        {
            ConnectionString = $"Data Source=studyflow-tests-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            _keepDatabaseAlive = new SqliteConnection(ConnectionString);
            _keepDatabaseAlive.Open();
        }

        var now = DateTimeOffset.UtcNow;
        Clock = new FakeTimeProvider(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)));

        _settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Database:Provider"] = _usesSqlServer ? "SqlServer" : "Sqlite",
            ["Database:MigrateOnStartup"] = "false",
            ["ConnectionStrings:Default"] = ConnectionString,
            ["Jwt:SigningKey"] = signingKey ?? string.Empty,
            ["Jwt:Issuer"] = Issuer,
            ["Jwt:Audience"] = Audience,
            ["Jwt:AccessTokenMinutes"] = "15",
            ["RefreshTokens:LifetimeDays"] = "60",
            ["RefreshTokens:MaxFamilyLifetimeDays"] = "180",
            ["RateLimiting:Auth:Enabled"] = "true",
            ["RateLimiting:Auth:PermitLimit"] = authPermitLimit.ToString(CultureInfo.InvariantCulture),
            ["RateLimiting:Auth:WindowSeconds"] = "60",
            ["RateLimiting:Session:Enabled"] = "true",
            ["RateLimiting:Session:PermitLimit"] = sessionPermitLimit.ToString(CultureInfo.InvariantCulture),
            ["RateLimiting:Session:WindowSeconds"] = "60",
            ["ForwardedHeaders:ForwardLimit"] = "1"
        };

        if (!omitForwardedHeadersEnabled)
        {
            _settings["ForwardedHeaders:Enabled"] = "false";
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            _settings[key] = value;
        }
    }

    /// <summary>Reloj falso compartido con la API (JWT, caducidades, bloqueo).</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>Cadena de la base (en memoria o SQL Server); permite abrir conexiones directas para inspeccionar la BD.</summary>
    public string ConnectionString { get; }

    /// <summary>Mensajes del host; solo se rellenan con SQL Server (ver <c>sqlServerConnectionString</c>).</summary>
    public ListLoggerProvider Logs { get; } = new();

    /// <summary>Interruptores para provocar fallos del servidor desde los tests (sin tocar producto).</summary>
    public TokenFaults TokenFaults { get; } = new();

    /// <summary>Correos encolados por la API (sustituye a <see cref="IEmailOutbox"/>: no se envía nada).</summary>
    public CapturingEmailOutbox Emails { get; } = new();

    /// <summary>Gancho tras la próxima verificación de contraseña (ver <see cref="HookedPasswordHasher"/>).</summary>
    public PasswordHasherHook PasswordHasherHook { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_settings));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            // Decorador sobre el servicio real: solo cambia cuando se activa un fallo.
            var faults = TokenFaults;
            services.RemoveAll<ITokenService>();
            services.AddSingleton<ITokenService>(sp => new FaultInjectingTokenService(
                new TokenService(sp.GetRequiredService<IOptions<JwtOptions>>(), sp.GetRequiredService<TimeProvider>()),
                faults));

            services.RemoveAll<IEmailOutbox>();
            services.AddSingleton<IEmailOutbox>(Emails);

            // Hasher real con un gancho opcional tras cada verificación (inactivo salvo que un test lo programe).
            var hook = PasswordHasherHook;
            services.RemoveAll<IPasswordHasher<AppUser>>();
            services.AddSingleton<IPasswordHasher<AppUser>>(new HookedPasswordHasher(hook));

            if (_usesSqlServer)
            {
                // Con SQL Server se guardan los mensajes del host: los tests informan de los reintentos (p. ej. interbloqueos).
                services.AddSingleton<ILoggerProvider>(Logs);
            }
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (_usesSqlServer)
        {
            return host;
        }

        // El esquema se crea con EnsureCreated: las migraciones son solo de SQL Server.
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _keepDatabaseAlive?.Dispose();
        }
    }
}
