using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public enum AuthFailure
{
    None,
    Validation,
    EmailTaken,
    InvalidCredentials,
    LockedOut,
    InvalidRefreshToken
}

public sealed record AuthResult(
    AuthResponse? Response,
    AuthFailure Failure,
    IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static AuthResult Success(AuthResponse response) => new(response, AuthFailure.None);

    public static AuthResult Fail(AuthFailure failure) => new(null, failure);

    public static AuthResult Invalid(IReadOnlyDictionary<string, string[]> errors) =>
        new(null, AuthFailure.Validation, errors);
}

public interface IAuthService
{
    Task<AuthResult> RegisterAsync(string email, string password, string displayName, string? deviceName, CancellationToken cancellationToken);

    Task<AuthResult> LoginAsync(string email, string password, string? deviceName, CancellationToken cancellationToken);

    Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    Task LogoutAsync(string refreshToken, CancellationToken cancellationToken);
}

/// <summary>
/// Alta, acceso, rotación y revocación de sesiones. Cada acceso abre una familia de sesiones
/// (un dispositivo); cada renovación la rota. Reutilizar un token ya rotado revoca la familia.
/// </summary>
public sealed partial class AuthService(
    AppDbContext db,
    UserManager<AppUser> users,
    IPasswordHasher<AppUser> passwordHasher,
    ITokenService tokens,
    IEmailOutbox emailOutbox,
    IOptions<RefreshTokenOptions> refreshOptions,
    TimeProvider timeProvider,
    ILogger<AuthService> logger) : IAuthService
{
    /// <summary>
    /// Conservación de las sesiones revocadas sin sucesor (cierre de sesión o familia revocada). No sirven
    /// para detectar reutilización (presentarlas o no encontrarlas da el mismo 401); se guardan unos días
    /// solo para diagnosticar incidentes recientes. Las sesiones rotadas, en cambio, se conservan hasta su
    /// caducidad: son las que permiten detectar que un token robado se usó antes que el legítimo.
    /// </summary>
    private static readonly TimeSpan RevokedSessionRetention = TimeSpan.FromDays(7);

    /// <summary>Tope de filas borradas por limpieza: el coste de cada acceso o renovación queda acotado.</summary>
    private const int CleanupBatchSize = 200;

    private static readonly AppUser DummyUser = new();
    private static string? s_dummyPasswordHash;

    public async Task<AuthResult> RegisterAsync(
        string email, string password, string displayName, string? deviceName, CancellationToken cancellationToken)
    {
        if (await users.FindByEmailAsync(email).ConfigureAwait(false) is not null)
        {
            return AuthResult.Fail(AuthFailure.EmailTaken);
        }

        // La cuenta y su primera sesión se confirman juntas: si falla o se cancela la sesión, no queda una
        // cuenta huérfana que haga fallar el reintento con 409. La estrategia de ejecución repite el bloque
        // completo ante fallos transitorios de SQL Server (EnableRetryOnFailure).
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            var (result, confirmationCode) = await strategy.ExecuteAsync(
                ct => RegisterInTransactionAsync(email, password, displayName, deviceName, ct),
                cancellationToken).ConfigureAwait(false);

            // Solo tras confirmar la transacción: un alta revertida no debe enviar correo.
            if (result.Response is { } response && confirmationCode is not null)
            {
                emailOutbox.TryEnqueue(EmailTemplates.EmailConfirmation(response.Email, confirmationCode));
            }

            return result;
        }
        catch (DbUpdateException)
        {
            // Alta simultánea con el mismo email: el índice único decide.
            db.ChangeTracker.Clear();
            if (await users.FindByEmailAsync(email).ConfigureAwait(false) is not null)
            {
                return AuthResult.Fail(AuthFailure.EmailTaken);
            }

            throw;
        }
    }

    public async Task<AuthResult> LoginAsync(
        string email, string password, string? deviceName, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(email).ConfigureAwait(false);
        if (user is null)
        {
            // Igualar el coste con el caso de cuenta existente para no revelar qué emails existen.
            passwordHasher.VerifyHashedPassword(DummyUser, GetDummyPasswordHash(), password);
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        var userId = user.Id;
        if (IsLockedOut(user.LockoutEnabled, user.LockoutEnd))
        {
            LogLoginLockedOut(userId);
            return AuthResult.Fail(AuthFailure.LockedOut);
        }

        // A partir de aquí la cuenta solo se modifica con sentencias atómicas (también el rehash, sin tocar el sello: ver
        // AccountPassword). Se desvincula la entidad para que nada quede pendiente de guardar con la sesión.
        db.Entry(user).State = EntityState.Detached;

        var verifiedPasswordHash = await AccountPassword.VerifyAsync(db, passwordHasher, user, password).ConfigureAwait(false);
        if (verifiedPasswordHash is null)
        {
            if (await AccountLockout.RegisterFailedAccessAsync(db, users.Options.Lockout, timeProvider, userId).ConfigureAwait(false))
            {
                LogLoginLockedOut(userId);
                return AuthResult.Fail(AuthFailure.LockedOut);
            }

            LogLoginFailed(userId);
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        var state = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.LockoutEnabled, u.LockoutEnd, u.AccessFailedCount, u.SecurityStamp, u.PasswordHash })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (state is null)
        {
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        // La contraseña cambió mientras se verificaba (p. ej. un restablecimiento simultáneo): la verificada ya no vale y
        // no debe emitirse una sesión con el sello nuevo. Un rehash simultáneo de la misma contraseña sí vale.
        if (!AccountPassword.StillValid(passwordHasher, user, verifiedPasswordHash, state.PasswordHash, password))
        {
            LogLoginPasswordChanged(userId);
            return AuthResult.Fail(AuthFailure.InvalidCredentials);
        }

        // Fallos simultáneos pueden haber bloqueado la cuenta mientras se verificaba la contraseña.
        if (IsLockedOut(state.LockoutEnabled, state.LockoutEnd))
        {
            LogLoginLockedOut(userId);
            return AuthResult.Fail(AuthFailure.LockedOut);
        }

        if (state.AccessFailedCount > 0)
        {
            await ResetAccessFailedCountAsync(userId).ConfigureAwait(false);
        }

        var now = UtcNow();
        await DeleteStaleSessionsAsync(userId, now, cancellationToken).ConfigureAwait(false);

        var (session, plainToken) = CreateSession(
            userId, RefreshFamily.NewId(now), deviceName, now, GetFamilyExpiresAt(now), state.SecurityStamp);
        db.RefreshSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return AuthResult.Success(BuildResponse(user, plainToken, state.SecurityStamp));
    }

    public async Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var hash = tokens.HashRefreshToken(refreshToken);
        var session = await db.RefreshSessions
            .SingleOrDefaultAsync(s => s.TokenHash == hash, cancellationToken)
            .ConfigureAwait(false);

        if (session is null)
        {
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        var now = UtcNow();
        if (session.ReplacedBySessionId is not null)
        {
            // Token ya rotado presentado otra vez: posible robo, se revoca toda la familia.
            var revoked = await RevokeFamilyAsync(session.FamilyId, now, cancellationToken).ConfigureAwait(false);
            LogRefreshReuseDetected(session.UserId, session.FamilyId, revoked);
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        if (session.RevokedAtUtc is not null || session.ExpiresAtUtc <= now)
        {
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        var familyExpiresAt = await GetFamilyExpiresAtAsync(session.FamilyId, cancellationToken).ConfigureAwait(false);
        if (familyExpiresAt <= now)
        {
            // Tope absoluto: aunque la sesión se use a diario, el dispositivo debe volver a iniciar sesión.
            LogFamilyLifetimeExceeded(session.UserId, session.FamilyId);
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        var user = await users.FindByIdAsync(session.UserId.ToString()).ConfigureAwait(false);
        if (user is null)
        {
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        // La sesión se creó con otro sello (contraseña restablecida, quizá en plena carrera con su creación): no renueva
        // y se revoca la familia. Las sesiones sin resumen (anteriores a la columna) tampoco.
        if (!SecurityStampClaim.Matches(session.SecurityStampDigest, user.SecurityStamp))
        {
            await RevokeFamilyAsync(session.FamilyId, now, cancellationToken).ConfigureAwait(false);
            LogRefreshStampMismatch(session.UserId, session.FamilyId);
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        var (next, plainToken) = CreateSession(
            user.Id, session.FamilyId, session.DeviceName, now, familyExpiresAt, user.SecurityStamp);
        session.RevokedAtUtc = now;
        session.ReplacedBySessionId = next.Id;
        db.RefreshSessions.Add(next);

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Otra renovación con el mismo token ganó la carrera: solo existe un sucesor válido.
            LogRefreshRaceLost(session.UserId, session.FamilyId);
            return AuthResult.Fail(AuthFailure.InvalidRefreshToken);
        }

        await DeleteStaleSessionsAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        return AuthResult.Success(BuildResponse(user, plainToken, user.SecurityStamp));
    }

    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var hash = tokens.HashRefreshToken(refreshToken);
        var familyId = await db.RefreshSessions
            .AsNoTracking()
            .Where(s => s.TokenHash == hash)
            .Select(s => (Guid?)s.FamilyId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (familyId is null)
        {
            return;
        }

        await RevokeFamilyAsync(familyId.Value, UtcNow(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Crea la cuenta, su primera sesión y su código de confirmación de correo (sin espera previa) en una transacción.
    /// Devuelve también el código en claro para encolar el correo tras confirmar.
    /// </summary>
    private async Task<(AuthResult Result, string? ConfirmationCode)> RegisterInTransactionAsync(
        string email, string password, string displayName, string? deviceName, CancellationToken cancellationToken)
    {
        // Cada intento de la estrategia de ejecución empieza limpio (un intento anterior pudo dejar entidades).
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var now = UtcNow();
            var user = new AppUser
            {
                Id = Guid.CreateVersion7(),
                UserName = email,
                Email = email,
                DisplayName = displayName,
                CreatedAtUtc = now
            };

            var result = await users.CreateAsync(user, password).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                // Sin Commit: la transacción se revierte al liberarse.
                return (MapIdentityFailure(result), null);
            }

            var (session, plainToken) = CreateSession(
                user.Id, RefreshFamily.NewId(now), deviceName, now, GetFamilyExpiresAt(now), user.SecurityStamp);
            db.RefreshSessions.Add(session);
            var (confirmation, code) = EmailCodes.Create(user.Id, EmailCodePurpose.EmailConfirmation, now);
            db.EmailCodes.Add(confirmation);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            LogAccountCreated(user.Id);
            return (AuthResult.Success(BuildResponse(user, plainToken, user.SecurityStamp)), code);
        }
    }

    /// <summary>
    /// Reinicio atómico: no depende de la entidad cargada ni puede dejarla pendiente de guardar. Sin el token
    /// de la petición: la contraseña ya se verificó y el contador debe reflejarlo aunque el cliente aborte.
    /// </summary>
    private Task<int> ResetAccessFailedCountAsync(Guid userId)
    {
        var stamp = Guid.NewGuid().ToString();
        return db.Users
            .Where(u => u.Id == userId && u.AccessFailedCount > 0)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.AccessFailedCount, 0)
                    .SetProperty(u => u.ConcurrencyStamp, stamp),
                CancellationToken.None);
    }

    /// <summary>
    /// Borra, como mucho <see cref="CleanupBatchSize"/> filas de la cuenta (índice por <c>UserId</c>): las
    /// caducadas (rotadas o no: un token caducado ya se rechaza sin necesidad de su fila) y las revocadas sin
    /// sucesor hace más de <see cref="RevokedSessionRetention"/>. Es mantenimiento: si falla, no impide el acceso.
    /// </summary>
    private async Task DeleteStaleSessionsAsync(Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var revokedBefore = now - RevokedSessionRetention;
        try
        {
            var deleted = await db.RefreshSessions
                .Where(s => s.UserId == userId
                    && (s.ExpiresAtUtc <= now
                        || (s.ReplacedBySessionId == null && s.RevokedAtUtc != null && s.RevokedAtUtc <= revokedBefore)))
                .OrderBy(s => s.ExpiresAtUtc)
                .Take(CleanupBatchSize)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (deleted > 0)
            {
                LogSessionsCleaned(userId, deleted);
            }
        }
        catch (Exception ex) when (ex is DbException or RetryLimitExceededException)
        {
            LogSessionCleanupFailed(userId, ex);
        }
    }

    private async Task<DateTime> GetFamilyExpiresAtAsync(Guid familyId, CancellationToken cancellationToken)
    {
        // Familias anteriores a los identificadores v7: se usa la sesión más antigua que se conserve.
        var createdAt = RefreshFamily.TryGetCreatedAtUtc(familyId)
            ?? await db.RefreshSessions
                .Where(s => s.FamilyId == familyId)
                .MinAsync(s => s.CreatedAtUtc, cancellationToken)
                .ConfigureAwait(false);

        return GetFamilyExpiresAt(createdAt);
    }

    private DateTime GetFamilyExpiresAt(DateTime familyCreatedAtUtc) =>
        familyCreatedAtUtc.AddDays(refreshOptions.Value.MaxFamilyLifetimeDays);

    private (RefreshSession Session, string PlainToken) CreateSession(
        Guid userId, Guid familyId, string? deviceName, DateTime now, DateTime familyExpiresAtUtc, string? securityStamp)
    {
        var plainToken = tokens.GenerateRefreshToken();

        // Caducidad deslizante: cada rotación renueva la vigencia completa, sin pasar el tope de la familia.
        var expiresAt = now.AddDays(refreshOptions.Value.LifetimeDays);
        if (expiresAt > familyExpiresAtUtc)
        {
            expiresAt = familyExpiresAtUtc;
        }

        var session = new RefreshSession
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = tokens.HashRefreshToken(plainToken),
            DeviceName = deviceName,
            CreatedAtUtc = now,
            ExpiresAtUtc = expiresAt,
            SecurityStampDigest = SecurityStampClaim.Compute(securityStamp)
        };

        return (session, plainToken);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, DateTime now, CancellationToken cancellationToken) =>
        db.RefreshSessions
            .Where(s => s.FamilyId == familyId && s.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, (DateTime?)now), cancellationToken);

    private bool IsLockedOut(bool lockoutEnabled, DateTimeOffset? lockoutEnd) =>
        AccountLockout.IsLockedOut(lockoutEnabled, lockoutEnd, timeProvider);

    /// <summary>
    /// <paramref name="securityStamp"/> es el sello vigente en la base: en el acceso se relee tras verificar la
    /// contraseña, porque Identity lo cambia si rehace el hash y la entidad ya está desvinculada.
    /// </summary>
    private AuthResponse BuildResponse(AppUser user, string refreshToken, string? securityStamp)
    {
        var access = tokens.CreateAccessToken(user.Id, securityStamp);
        return new AuthResponse(
            user.Id,
            user.Email ?? string.Empty,
            user.DisplayName,
            access.Token,
            access.ExpiresAtUtc,
            refreshToken,
            user.EmailConfirmed);
    }

    private static AuthResult MapIdentityFailure(IdentityResult result)
    {
        var codes = result.Errors.Select(e => e.Code).ToArray();
        if (codes.Any(c => c is "DuplicateEmail" or "DuplicateUserName"))
        {
            return AuthResult.Fail(AuthFailure.EmailTaken);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (codes.Any(c => c.StartsWith("Password", StringComparison.Ordinal)))
        {
            errors["password"] = ["La contraseña no es válida."];
        }

        if (codes.Any(c => c is "InvalidEmail" or "InvalidUserName"))
        {
            errors["email"] = ["El email no es válido."];
        }

        if (errors.Count == 0)
        {
            throw new InvalidOperationException($"Identity rechazó el alta: {string.Join(", ", codes)}.");
        }

        return AuthResult.Invalid(errors);
    }

    private string GetDummyPasswordHash() =>
        s_dummyPasswordHash ??= passwordHasher.HashPassword(DummyUser, Guid.NewGuid().ToString("N"));

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information, Message = "Cuenta {AccountId} creada.")]
    private partial void LogAccountCreated(Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Acceso fallido para la cuenta {AccountId}.")]
    private partial void LogLoginFailed(Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Acceso a la cuenta {AccountId} rechazado: la contraseña cambió mientras se verificaba.")]
    private partial void LogLoginPasswordChanged(Guid accountId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Renovación rechazada en la cuenta {AccountId}: la familia {FamilyId} se creó con otro sello de seguridad.")]
    private partial void LogRefreshStampMismatch(Guid accountId, Guid familyId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cuenta {AccountId} bloqueada temporalmente por intentos fallidos.")]
    private partial void LogLoginLockedOut(Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Reutilización de token de refresco en la cuenta {AccountId}; familia {FamilyId} revocada ({Revoked} sesiones).")]
    private partial void LogRefreshReuseDetected(Guid accountId, Guid familyId, int revoked);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Renovación concurrente rechazada en la cuenta {AccountId}, familia {FamilyId}.")]
    private partial void LogRefreshRaceLost(Guid accountId, Guid familyId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Familia {FamilyId} de la cuenta {AccountId} superó su vida máxima; se exige un nuevo acceso.")]
    private partial void LogFamilyLifetimeExceeded(Guid accountId, Guid familyId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Borradas {Deleted} sesiones de refresco obsoletas de la cuenta {AccountId}.")]
    private partial void LogSessionsCleaned(Guid accountId, int deleted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron borrar las sesiones obsoletas de la cuenta {AccountId}.")]
    private partial void LogSessionCleanupFailed(Guid accountId, Exception exception);
}
