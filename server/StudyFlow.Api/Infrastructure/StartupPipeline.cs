using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Infrastructure;

/// <summary>Pasos de arranque que dependen del entorno: cabeceras reenviadas, aviso del correo y migraciones.</summary>
internal static partial class StartupPipeline
{
    // Variable integrada de ASP.NET Core (ASPNETCORE_FORWARDEDHEADERS_ENABLED): añade su propio middleware.
    private const string BuiltInForwardedHeadersKey = "FORWARDEDHEADERS_ENABLED";

    /// <summary>
    /// Aplica <c>X-Forwarded-For</c>/<c>X-Forwarded-Proto</c> si <c>ForwardedHeaders:Enabled</c> lo pide o, sin
    /// valor explícito, si se detecta Azure App Service. Debe ir antes de la redirección HTTPS y del limitador.
    /// </summary>
    public static WebApplication UseStudyFlowForwardedHeaders(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<IOptions<ForwardedHeadersSettings>>().Value;
        // Igual que el host: solo el texto "true" (sin distinguir mayúsculas) la activa; "1" u otro valor no lanza.
        var builtInEnabled = string.Equals(
            app.Configuration[BuiltInForwardedHeadersKey], "true", StringComparison.OrdinalIgnoreCase);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StartupPipeline));

        LogForwardedHeadersDecision(logger, settings.Enabled, ForwardedHeadersSettings.Resolve(app.Configuration));

        if (builtInEnabled)
        {
            // El host ya registra el middleware (con estas mismas opciones); aplicarlo dos veces consumiría
            // entradas de X-Forwarded-For añadidas por el cliente.
            LogBuiltInForwardedHeaders(logger);
            return app;
        }

        if (settings.Enabled)
        {
            app.UseForwardedHeaders();
        }
        else if (!app.Environment.IsDevelopment())
        {
            LogForwardedHeadersDisabled(logger, app.Environment.EnvironmentName);
        }

        return app;
    }

    /// <summary>
    /// Fuera de <c>Development</c> y sin <c>Email:Smtp:Host</c>, los correos (códigos de recuperación y de confirmación)
    /// no se envían: se registra un error al arrancar, pero se arranca (el resto de la API funciona).
    /// </summary>
    public static WebApplication ReportEmailConfiguration(this WebApplication app)
    {
        var email = app.Services.GetRequiredService<IOptions<EmailOptions>>().Value;
        if (!email.HasSmtpHost && !app.Environment.IsDevelopment())
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StartupPipeline));
            LogEmailNotConfigured(logger, app.Environment.EnvironmentName);
        }

        return app;
    }

    /// <summary>
    /// Migra al arrancar solo en <c>Development</c> con SQL Server. En otros entornos se migra con un script
    /// idempotente: arrancar no depende de que la base (p. ej. Azure SQL en pausa) responda a tiempo.
    /// </summary>
    public static async Task MigrateDatabaseIfConfiguredAsync(this WebApplication app)
    {
        var database = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!database.MigrateOnStartup || database.Provider != DatabaseProvider.SqlServer)
        {
            return;
        }

        if (!app.Environment.IsDevelopment())
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StartupPipeline));
            LogMigrateOnStartupIgnored(logger, app.Environment.EnvironmentName);
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(app.Lifetime.ApplicationStopping).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Cabeceras reenviadas: Enabled={Enabled} (origen: {Decision}; Explicit = 'ForwardedHeaders:Enabled' " +
                  "definido, AppServiceDetected = sin valor explícito y con WEBSITE_SITE_NAME, DefaultDisabled = " +
                  "sin valor explícito ni App Service).")]
    private static partial void LogForwardedHeadersDecision(ILogger logger, bool enabled, ForwardedHeadersDecision decision);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "ForwardedHeaders:Enabled es false en el entorno {Environment}: la IP del cliente y el esquema serán " +
                  "los del proxy. Tras Azure App Service todos los clientes compartirán el límite de peticiones " +
                  "y la redirección HTTPS verá siempre http. Configura 'ForwardedHeaders__Enabled=true' si hay un proxy de confianza delante.")]
    private static partial void LogForwardedHeadersDisabled(ILogger logger, string environment);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "ASPNETCORE_FORWARDEDHEADERS_ENABLED está activo: se usa el middleware integrado con la configuración " +
                  "de 'ForwardedHeaders'. Se recomienda quitar esa variable y usar 'ForwardedHeaders__Enabled'.")]
    private static partial void LogBuiltInForwardedHeaders(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Database:MigrateOnStartup se ignora en el entorno {Environment}. Aplica las migraciones con el " +
                  "script idempotente (ver README).")]
    private static partial void LogMigrateOnStartupIgnored(ILogger logger, string environment);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "No hay servidor SMTP configurado (Email:Smtp:Host) en el entorno {Environment}: los códigos de recuperación de la contraseña y de confirmación del correo no se enviarán.")]
    private static partial void LogEmailNotConfigured(ILogger logger, string environment);
}
