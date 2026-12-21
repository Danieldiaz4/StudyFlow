using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Infrastructure;

internal static class ServiceCollectionExtensions
{
    private const long MaxRequestBodyBytes = 32 * 1024;
    private const int MaxWindowSeconds = 86_400;

    /// <summary>Opciones, base de datos, Identity, JWT, límites y servicios de la API.</summary>
    public static IServiceCollection AddStudyFlowApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddOptions<RefreshTokenOptions>().Bind(configuration.GetSection(RefreshTokenOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RefreshTokenOptions>, RefreshTokenOptionsValidator>();
        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddOptions<AuthRateLimitOptions>(AuthRateLimitOptions.CredentialsPolicy)
            .Bind(configuration.GetSection(AuthRateLimitOptions.CredentialsSectionName));
        // La renovación es legítima y frecuente (cada ~15 min por dispositivo): cubo propio y más holgado.
        services.AddOptions<AuthRateLimitOptions>(AuthRateLimitOptions.SessionPolicy)
            .Configure(o => o.PermitLimit = 60)
            .Bind(configuration.GetSection(AuthRateLimitOptions.SessionSectionName));
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.InvitationsPolicy)
            .Bind(configuration.GetSection(AccountRateLimitOptions.InvitationsSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.InvitationsSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.FriendRequestsPolicy)
            .Bind(configuration.GetSection(AccountRateLimitOptions.FriendRequestsSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.FriendRequestsSectionName))
            .ValidateOnStart();
        // Cubo holgado y común para el resto de endpoints sociales autenticados.
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.SocialPolicy)
            .Configure(o => o.PermitLimit = AccountRateLimitOptions.SocialDefaultPermitLimit)
            .Bind(configuration.GetSection(AccountRateLimitOptions.SocialSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.SocialSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.AccountDeletionPolicy)
            .Configure(o => o.PermitLimit = AccountRateLimitOptions.AccountDeletionDefaultPermitLimit)
            .Bind(configuration.GetSection(AccountRateLimitOptions.AccountDeletionSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.AccountDeletionSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.ReportsPolicy)
            .Configure(o =>
            {
                o.PermitLimit = AccountRateLimitOptions.ReportsDefaultPermitLimit;
                o.WindowSeconds = AccountRateLimitOptions.ReportsDefaultWindowSeconds;
            })
            .Bind(configuration.GetSection(AccountRateLimitOptions.ReportsSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.ReportsSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.EmailCodesPolicy)
            .Configure(o =>
            {
                o.PermitLimit = AccountRateLimitOptions.EmailCodesDefaultPermitLimit;
                o.WindowSeconds = AccountRateLimitOptions.EmailCodesDefaultWindowSeconds;
            })
            .Bind(configuration.GetSection(AccountRateLimitOptions.EmailCodesSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.EmailCodesSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.ChallengesPolicy)
            .Configure(o =>
            {
                o.PermitLimit = AccountRateLimitOptions.ChallengesDefaultPermitLimit;
                o.WindowSeconds = AccountRateLimitOptions.ChallengesDefaultWindowSeconds;
            })
            .Bind(configuration.GetSection(AccountRateLimitOptions.ChallengesSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.ChallengesSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.RoomsPolicy)
            .Configure(o =>
            {
                o.PermitLimit = AccountRateLimitOptions.RoomsDefaultPermitLimit;
                o.WindowSeconds = AccountRateLimitOptions.RoomsDefaultWindowSeconds;
            })
            .Bind(configuration.GetSection(AccountRateLimitOptions.RoomsSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.RoomsSectionName))
            .ValidateOnStart();
        services.AddOptions<AccountRateLimitOptions>(AccountRateLimitOptions.RoomPresencePolicy)
            .Configure(o =>
            {
                o.PermitLimit = AccountRateLimitOptions.RoomPresenceDefaultPermitLimit;
                o.WindowSeconds = AccountRateLimitOptions.RoomPresenceDefaultWindowSeconds;
            })
            .Bind(configuration.GetSection(AccountRateLimitOptions.RoomPresenceSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(AccountRateLimitOptions.RoomPresenceSectionName))
            .ValidateOnStart();
        // Por IP, encadenado con el cubo por cuenta: crear cuentas no permite eludir el límite de canjes.
        services.AddOptions<IpRateLimitOptions>(IpRateLimitOptions.FriendRequestsName)
            .Bind(configuration.GetSection(IpRateLimitOptions.FriendRequestsSectionName))
            .Validate(o => IsValidLimit(o.PermitLimit, o.WindowSeconds),
                LimitValidationMessage(IpRateLimitOptions.FriendRequestsSectionName))
            .ValidateOnStart();
        services.AddOptions<FriendsOptions>()
            .Bind(configuration.GetSection(FriendsOptions.SectionName))
            .Validate(o => o.MaxFriends >= 1 && o.MaxPendingOutgoingRequests >= 1 && o.MaxBlocks >= 1
                    && o.InvitationLifetimeDays is >= 1 and <= 365,
                "Friends: MaxFriends, MaxPendingOutgoingRequests y MaxBlocks deben ser ≥ 1 e InvitationLifetimeDays estar entre 1 y 365.")
            .ValidateOnStart();
        services.AddOptions<SharingOptions>()
            .Bind(configuration.GetSection(SharingOptions.SectionName))
            .Validate(o => o.MaxPostsPerAccount >= 1 && o.RecentWeeklyGoals >= 1,
                "Sharing: MaxPostsPerAccount y RecentWeeklyGoals deben ser ≥ 1.")
            .ValidateOnStart();
        services.AddOptions<ChallengesOptions>()
            .Bind(configuration.GetSection(ChallengesOptions.SectionName))
            .Validate(o => o.MaxParticipants >= 2 && o.MaxOpenChallengesPerAccount >= 1
                    && o.MinGoalMinutes >= 1 && o.MaxGoalMinutes >= o.MinGoalMinutes
                    && o.TitleMaxLength is >= 1 and <= 120
                    && o.MaxStartDaysAhead >= 1 && o.SubmissionWindowHours >= 0
                    && o.MaxSessionsPerSubmission >= 1 && o.RecentFinished >= 1,
                "Challenges: MaxParticipants debe ser ≥ 2, TitleMaxLength estar entre 1 y 120, MaxGoalMinutes ≥ MinGoalMinutes ≥ 1, SubmissionWindowHours ≥ 0 y el resto de límites ≥ 1.")
            .ValidateOnStart();
        services.AddOptions<RoomsOptions>()
            .Bind(configuration.GetSection(RoomsOptions.SectionName))
            .Validate(o => o.MinStudyMinutes >= 1 && o.MaxStudyMinutes >= o.MinStudyMinutes
                    && o.MinBreakMinutes >= 1 && o.MaxBreakMinutes >= o.MinBreakMinutes
                    && o.MinBlocks >= 1 && o.MaxBlocks >= o.MinBlocks && o.MaxPlanMinutes >= o.MinStudyMinutes
                    && o.MinParticipants >= 2 && o.MaxParticipants >= o.MinParticipants
                    && o.MaxOpenRoomsPerAccount >= 1 && o.CodeLifetimeHours >= 1 && o.LobbyLifetimeHours >= 1
                    && o.PausedTimeoutMinutes >= 1 && o.MaxRoomLifetimeHours >= 1
                    && o.MaxRoomLifetimeHours * 60 >= o.MaxPlanMinutes
                    && o.PresenceTimeoutSeconds >= 1 && o.EndedRetentionDays >= 1,
                "Rooms: los mínimos deben ser ≥ 1 (MinParticipants ≥ 2), cada máximo ≥ su mínimo y MaxRoomLifetimeHours debe cubrir MaxPlanMinutes.")
            .ValidateOnStart();
        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddOptions<ForwardedHeadersSettings>()
            .Bind(configuration.GetSection(ForwardedHeadersSettings.SectionName))
            // Sin valor explícito, se activa solo en Azure App Service (se evalúa al construir las opciones).
            .PostConfigure(o =>
            {
                var decision = ForwardedHeadersSettings.Resolve(configuration);
                if (decision != ForwardedHeadersDecision.Explicit)
                {
                    o.Enabled = decision == ForwardedHeadersDecision.AppServiceDetected;
                }
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ForwardedHeadersSettings>, ForwardedHeadersSettingsValidator>();

        services.AddStudyFlowForwardedHeaders();
        services.AddStudyFlowProblemDetails();
        services.AddStudyFlowDatabase();
        services.AddStudyFlowIdentity();
        services.AddStudyFlowAuthentication();
        services.AddStudyFlowRateLimiting();

        // Los cuerpos de esta API son pequeños.
        services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(
            o => o.Limits.MaxRequestBodySize = MaxRequestBodyBytes);
        services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = MaxRequestBodyBytes);
        // El cuerpo mal formado se responde con 400 (ProblemDetails vía StatusCodePages) en todos los entornos.
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

        services.AddHealthChecks();

        services.AddSingleton<ITokenService, TokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IFriendsService, FriendsService>();
        services.AddScoped<ISafetyService, SafetyService>();
        services.AddScoped<ISharingService, SharingService>();
        services.AddScoped<IChallengesService, ChallengesService>();
        services.AddScoped<IRoomsService, RoomsService>();
        services.AddScoped<IEmailCodeService, EmailCodeService>();
        services.AddStudyFlowEmail();

        return services;
    }

    /// <summary>
    /// Cola en memoria, remitente (SMTP si <c>Email:Smtp:Host</c> tiene valor; si no, solo registro) y el servicio en
    /// segundo plano que envía.
    /// </summary>
    private static void AddStudyFlowEmail(this IServiceCollection services)
    {
        services.AddSingleton<EmailOutbox>();
        services.AddSingleton<IEmailOutbox>(sp => sp.GetRequiredService<EmailOutbox>());
        services.TryAddSingleton(EmailRetryPolicy.Default);
        services.AddSingleton<IEmailSender>(sp =>
            sp.GetRequiredService<IOptions<EmailOptions>>().Value.HasSmtpHost
                ? ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp)
                : ActivatorUtilities.CreateInstance<LogOnlyEmailSender>(sp));
        services.AddHostedService<EmailDispatcher>();
    }

    private static void AddStudyFlowProblemDetails(this IServiceCollection services) =>
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            var status = problem.Status ?? context.HttpContext.Response.StatusCode;
            problem.Extensions.TryAdd("code", ErrorCodes.FromStatusCode(status));
            if (status >= StatusCodes.Status500InternalServerError)
            {
                // Nunca se exponen detalles internos.
                problem.Title = "Se ha producido un error inesperado.";
                problem.Detail = null;
                problem.Extensions.Remove("exception");
            }
        });

    private static void AddStudyFlowDatabase(this IServiceCollection services) =>
        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var database = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "Falta 'ConnectionStrings:Default' (en Azure: cadena de conexión 'Default' o 'ConnectionStrings__Default').");
            }

            switch (database.Provider)
            {
                case DatabaseProvider.Sqlite:
                    options.UseSqlite(connectionString);
                    break;
                case DatabaseProvider.SqlServer:
                    // Reintentos ante fallos transitorios de Azure SQL (p. ej. reanudación tras pausa automática).
                    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure());
                    break;
                default:
                    throw new InvalidOperationException($"Proveedor de base de datos no soportado: {database.Provider}.");
            }
        });

    private static void AddStudyFlowIdentity(this IServiceCollection services) =>
        services.AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                // El nombre de usuario interno es el email; se permite cualquier carácter válido en él.
                options.User.AllowedUserNameCharacters = string.Empty;

                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);

                options.SignIn.RequireConfirmedEmail = false;
                options.SignIn.RequireConfirmedAccount = false;
            })
            .AddEntityFrameworkStores<AppDbContext>();

    private static void AddStudyFlowAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, JwtBearerSetup>();
        services.AddAuthorization();
    }

    /// <summary>
    /// Opciones de <see cref="ForwardedHeadersOptions"/> para App Service: solo <c>X-Forwarded-For</c> y
    /// <c>X-Forwarded-Proto</c>, y solo las últimas <c>ForwardLimit</c> entradas (las que añade el proxy).
    /// El middleware se activa en <c>Program</c> según <c>ForwardedHeaders:Enabled</c> (o la detección de App Service).
    /// </summary>
    private static void AddStudyFlowForwardedHeaders(this IServiceCollection services) =>
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ForwardedHeadersSettings>>((options, settings) =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = settings.Value.ForwardLimit;
                // Las IP del front-end de App Service no son fijas: se confía en el salto inmediato.
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });

    private static void AddStudyFlowRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRateLimitedAsync;
            // Cada política tiene sus propios cubos aunque la clave (IP) coincida.
            options.AddPolicy(AuthRateLimitOptions.CredentialsPolicy,
                httpContext => GetClientPartition(httpContext, AuthRateLimitOptions.CredentialsPolicy));
            options.AddPolicy(AuthRateLimitOptions.SessionPolicy,
                httpContext => GetClientPartition(httpContext, AuthRateLimitOptions.SessionPolicy));
            // Por cuenta: el limitador va después de la autenticación (ver Program).
            options.AddPolicy(AccountRateLimitOptions.InvitationsPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.InvitationsPolicy));
            options.AddPolicy(AccountRateLimitOptions.FriendRequestsPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.FriendRequestsPolicy));
            options.AddPolicy(AccountRateLimitOptions.SocialPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.SocialPolicy));
            options.AddPolicy(AccountRateLimitOptions.AccountDeletionPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.AccountDeletionPolicy));
            options.AddPolicy(AccountRateLimitOptions.ReportsPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.ReportsPolicy));
            options.AddPolicy(AccountRateLimitOptions.EmailCodesPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.EmailCodesPolicy));
            options.AddPolicy(AccountRateLimitOptions.ChallengesPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.ChallengesPolicy));
            options.AddPolicy(AccountRateLimitOptions.RoomsPolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.RoomsPolicy));
            options.AddPolicy(AccountRateLimitOptions.RoomPresencePolicy,
                httpContext => GetAccountPartition(httpContext, AccountRateLimitOptions.RoomPresencePolicy));
            // Cubos por IP adicionales (p. ej. POST /friend-requests), encadenados con la política del endpoint.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(GetIpMetadataPartition);
        });

    private static bool IsValidLimit(int permitLimit, int windowSeconds) =>
        permitLimit >= 1 && windowSeconds is >= 1 and <= MaxWindowSeconds;

    private static string LimitValidationMessage(string sectionName) =>
        $"{sectionName}: PermitLimit debe ser ≥ 1 y WindowSeconds estar entre 1 y {MaxWindowSeconds}.";

    /// <summary>
    /// Limitador global: solo actúa en endpoints con <see cref="IpRateLimitMetadata"/> (cubo por IP); el
    /// middleware lo encadena con la política del endpoint, así que ambos deben permitir la petición.
    /// </summary>
    private static RateLimitPartition<string> GetIpMetadataPartition(HttpContext httpContext)
    {
        var metadata = httpContext.GetEndpoint()?.Metadata.GetMetadata<IpRateLimitMetadata>();
        if (metadata is null)
        {
            return RateLimitPartition.GetNoLimiter(string.Empty);
        }

        var limits = httpContext.RequestServices
            .GetRequiredService<IOptionsMonitor<IpRateLimitOptions>>()
            .Get(metadata.OptionsName);
        var partitionKey = metadata.OptionsName + ":" + GetClientKey(httpContext.Connection.RemoteIpAddress);
        return CreateFixedWindowPartition(partitionKey, limits.Enabled, limits.PermitLimit, limits.WindowSeconds);
    }

    private static RateLimitPartition<string> GetAccountPartition(HttpContext httpContext, string policyName)
    {
        var limits = httpContext.RequestServices
            .GetRequiredService<IOptionsMonitor<AccountRateLimitOptions>>()
            .Get(policyName);
        var accountId = httpContext.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var partitionKey = string.IsNullOrEmpty(accountId)
            ? "ip:" + GetClientKey(httpContext.Connection.RemoteIpAddress)
            : "account:" + accountId;

        return CreateFixedWindowPartition(partitionKey, limits.Enabled, limits.PermitLimit, limits.WindowSeconds);
    }

    private static RateLimitPartition<string> GetClientPartition(HttpContext httpContext, string policyName)
    {
        var limits = httpContext.RequestServices
            .GetRequiredService<IOptionsMonitor<AuthRateLimitOptions>>()
            .Get(policyName);
        var partitionKey = GetClientKey(httpContext.Connection.RemoteIpAddress);
        return CreateFixedWindowPartition(partitionKey, limits.Enabled, limits.PermitLimit, limits.WindowSeconds);
    }

    private static RateLimitPartition<string> CreateFixedWindowPartition(
        string partitionKey, bool enabled, int permitLimit, int windowSeconds)
    {
        if (!enabled)
        {
            return RateLimitPartition.GetNoLimiter(partitionKey);
        }

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, permitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, windowSeconds)),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }

    /// <summary>
    /// IPv4 por dirección; IPv6 por prefijo /64 (un cliente suele disponer de todo el /64 y podría
    /// rotar direcciones para estrenar cubo).
    /// </summary>
    internal static string GetClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }

    private static async ValueTask WriteRateLimitedAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            httpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        var problems = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Demasiadas peticiones. Inténtalo más tarde.",
                Extensions = { ["code"] = ErrorCodes.RateLimited }
            }
        }).ConfigureAwait(false);
    }
}
