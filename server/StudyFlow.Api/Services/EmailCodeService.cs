using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

public enum EmailConfirmationRequestResult
{
    /// <summary>Correo encolado o, dentro de la espera de 60 s, nada nuevo (misma respuesta).</summary>
    Accepted,

    AlreadyConfirmed,

    /// <summary>La cuenta del token ya no existe.</summary>
    UnknownAccount
}

public enum ConfirmEmailStatus
{
    Confirmed,

    /// <summary>Código erróneo, caducado, agotado o inexistente.</summary>
    InvalidCode,

    UnknownAccount
}

public sealed record ConfirmEmailResult(ConfirmEmailStatus Status, MeResponse? Me = null);

/// <summary>Recuperación de la contraseña y confirmación del correo con códigos de 6 dígitos.</summary>
public interface IEmailCodeService
{
    /// <summary>
    /// Si el email tiene cuenta, no se envió otro código en los últimos 60 s y quedan envíos en la ventana de 1 h,
    /// sustituye su código de recuperación y encola el correo. Sin cuenta no hace nada: la respuesta es la misma.
    /// </summary>
    Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Comprueba el código y, si es correcto, en una transacción cambia la contraseña y el <c>SecurityStamp</c>, reinicia
    /// el contador de fallos, confirma el correo, borra los códigos de la cuenta y revoca todas sus sesiones de refresco.
    /// <c>false</c> si el código no vale o el email no tiene cuenta (indistinguibles).
    /// </summary>
    Task<bool> ResetPasswordAsync(string email, string code, string newPassword, CancellationToken cancellationToken);

    Task<EmailConfirmationRequestResult> RequestEmailConfirmationAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Confirma el correo con el código. Con el correo ya confirmado, responde con el perfil (idempotente).</summary>
    Task<ConfirmEmailResult> ConfirmEmailAsync(Guid accountId, string code, CancellationToken cancellationToken);
}

/// <summary>
/// Códigos de un solo uso por correo (tabla <c>EmailCodes</c>). Las escrituras son sentencias atómicas: pedir un código
/// nuevo solo sustituye la fila si pasó la espera y quedan envíos en la ventana de 1 h, y cada comprobación reserva antes
/// un intento (del código y de la ventana), así que ni siquiera
/// con peticiones simultáneas se comprueba un código más de <see cref="EmailCodes.MaxFailedAttempts"/> veces ni se
/// superan <see cref="EmailCodes.MaxFailedAttemptsPerWindow"/> fallos por ventana.
/// </summary>
public sealed partial class EmailCodeService(
    AppDbContext db,
    UserManager<AppUser> users,
    IPasswordHasher<AppUser> passwordHasher,
    IEmailOutbox outbox,
    TimeProvider timeProvider,
    ILogger<EmailCodeService> logger) : IEmailCodeService
{
    /// <summary>Hash con el que se iguala el coste cuando el email no tiene cuenta.</summary>
    private static readonly string DummyCodeHash = EmailCodes.Hash(EmailCodePurpose.PasswordReset, Guid.Empty, "000000");

    public async Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken)
    {
        var account = await FindByEmailAsync(email, cancellationToken).ConfigureAwait(false);
        if (account is null || string.IsNullOrEmpty(account.Email))
        {
            return;
        }

        var code = await IssueCodeAsync(account.Id, EmailCodePurpose.PasswordReset, cancellationToken).ConfigureAwait(false);
        if (code is not null)
        {
            outbox.TryEnqueue(EmailTemplates.PasswordReset(account.Email, code));
            LogCodeIssued(account.Id, EmailCodePurpose.PasswordReset);
        }
    }

    public async Task<bool> ResetPasswordAsync(
        string email, string code, string newPassword, CancellationToken cancellationToken)
    {
        var account = await FindByEmailAsync(email, cancellationToken).ConfigureAwait(false);
        if (account is null)
        {
            // Igualar el coste con el caso de cuenta existente para no revelar qué emails existen.
            _ = EmailCodes.HashesMatch(DummyCodeHash, EmailCodes.Hash(EmailCodePurpose.PasswordReset, Guid.Empty, code));
            return false;
        }

        var verified = await VerifyCodeAsync(account.Id, EmailCodePurpose.PasswordReset, code).ConfigureAwait(false);
        if (verified is null)
        {
            return false;
        }

        // El hasher de Identity no depende de la entidad: basta una instancia con el Id.
        var passwordHash = passwordHasher.HashPassword(new AppUser { Id = account.Id }, newPassword);
        var strategy = db.Database.CreateExecutionStrategy();
        var reset = await strategy.ExecuteAsync(
            ct => ResetInTransactionAsync(account.Id, verified, passwordHash, ct),
            cancellationToken).ConfigureAwait(false);

        if (reset)
        {
            LogPasswordReset(account.Id);
        }

        return reset;
    }

    public async Task<EmailConfirmationRequestResult> RequestEmailConfirmationAsync(
        Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => new { u.Email, u.EmailConfirmed })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (account is null)
        {
            return EmailConfirmationRequestResult.UnknownAccount;
        }

        if (account.EmailConfirmed)
        {
            return EmailConfirmationRequestResult.AlreadyConfirmed;
        }

        var code = await IssueCodeAsync(accountId, EmailCodePurpose.EmailConfirmation, cancellationToken).ConfigureAwait(false);
        if (code is not null && !string.IsNullOrEmpty(account.Email))
        {
            outbox.TryEnqueue(EmailTemplates.EmailConfirmation(account.Email, code));
            LogCodeIssued(accountId, EmailCodePurpose.EmailConfirmation);
        }

        return EmailConfirmationRequestResult.Accepted;
    }

    public async Task<ConfirmEmailResult> ConfirmEmailAsync(Guid accountId, string code, CancellationToken cancellationToken)
    {
        var confirmed = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => (bool?)u.EmailConfirmed)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (confirmed is null)
        {
            return new ConfirmEmailResult(ConfirmEmailStatus.UnknownAccount);
        }

        if (!confirmed.Value)
        {
            var verified = await VerifyCodeAsync(accountId, EmailCodePurpose.EmailConfirmation, code).ConfigureAwait(false);
            if (verified is null)
            {
                return new ConfirmEmailResult(ConfirmEmailStatus.InvalidCode);
            }

            var strategy = db.Database.CreateExecutionStrategy();
            var done = await strategy.ExecuteAsync(
                ct => ConfirmInTransactionAsync(accountId, verified, ct),
                cancellationToken).ConfigureAwait(false);
            if (!done)
            {
                return new ConfirmEmailResult(ConfirmEmailStatus.InvalidCode);
            }

            LogEmailConfirmed(accountId);
        }

        var me = await AccountService.QueryMeAsync(db, accountId, cancellationToken).ConfigureAwait(false);
        return me is null
            ? new ConfirmEmailResult(ConfirmEmailStatus.UnknownAccount)
            : new ConfirmEmailResult(ConfirmEmailStatus.Confirmed, me);
    }

    /// <summary>
    /// Emite un código nuevo si se puede, con una sola sentencia condicional por caso (de dos peticiones simultáneas solo
    /// gana una):
    /// <list type="bullet">
    /// <item>ventana terminada (1 h desde su primer envío) y pasada la espera de 60 s: empieza otra y se reinician todos
    /// los contadores;</item>
    /// <item>misma ventana: sustituye el código si pasó la espera de 60 s, quedan envíos y no se agotaron los fallos
    /// acumulados (que se conservan);</item>
    /// <item>sin fila: la crea.</item>
    /// </list>
    /// Devuelve el código en claro, o <c>null</c> si no se envía nada (espera, topes o una petición simultánea ganó).
    /// </summary>
    private async Task<string?> IssueCodeAsync(Guid accountId, EmailCodePurpose purpose, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var (fresh, code) = EmailCodes.Create(accountId, purpose, now);
        var windowStart = now - EmailCodes.LimitWindow;
        var cooldownStart = now - EmailCodes.ResendCooldown;

        var newWindow = await db.EmailCodes
            .Where(c => c.UserId == accountId && c.Purpose == purpose
                && c.WindowStartedAtUtc <= windowStart && c.CreatedAtUtc <= cooldownStart)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.CodeHash, fresh.CodeHash)
                    .SetProperty(c => c.CreatedAtUtc, now)
                    .SetProperty(c => c.ExpiresAtUtc, fresh.ExpiresAtUtc)
                    .SetProperty(c => c.FailedAttempts, 0)
                    .SetProperty(c => c.WindowStartedAtUtc, now)
                    .SetProperty(c => c.WindowSendCount, 1)
                    .SetProperty(c => c.WindowFailedAttempts, 0),
                cancellationToken)
            .ConfigureAwait(false);
        if (newWindow > 0)
        {
            return code;
        }

        var resent = await db.EmailCodes
            .Where(c => c.UserId == accountId && c.Purpose == purpose
                && c.WindowStartedAtUtc > windowStart
                && c.CreatedAtUtc <= cooldownStart
                && c.WindowSendCount < EmailCodes.MaxSendsPerWindow
                && c.WindowFailedAttempts < EmailCodes.MaxFailedAttemptsPerWindow)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.CodeHash, fresh.CodeHash)
                    .SetProperty(c => c.CreatedAtUtc, now)
                    .SetProperty(c => c.ExpiresAtUtc, fresh.ExpiresAtUtc)
                    .SetProperty(c => c.FailedAttempts, 0)
                    .SetProperty(c => c.WindowSendCount, c => c.WindowSendCount + 1),
                cancellationToken)
            .ConfigureAwait(false);
        if (resent > 0)
        {
            return code;
        }

        var exists = await db.EmailCodes
            .AnyAsync(c => c.UserId == accountId && c.Purpose == purpose, cancellationToken)
            .ConfigureAwait(false);
        if (exists)
        {
            LogCodeNotSent(accountId, purpose);
            return null;
        }

        db.EmailCodes.Add(fresh);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return code;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Otra petición simultánea creó la fila: cuenta como dentro de la espera.
            db.ChangeTracker.Clear();
            LogCodeNotSent(accountId, purpose);
            return null;
        }
    }

    /// <summary>
    /// Reserva un intento con una sentencia atómica (caducidad, intentos del código y fallos acumulados de la ventana en
    /// la condición; suma a los dos contadores) y compara el hash en tiempo constante. Devuelve el código verificado,
    /// o <c>null</c>. Un código caducado o agotado no se borra: su fila guarda los contadores hasta que termina la
    /// ventana (entonces sí se borra). Sin el token de la petición: abortar no debe librar a nadie de que el intento cuente.
    /// </summary>
    private async Task<VerifiedCode?> VerifyCodeAsync(Guid accountId, EmailCodePurpose purpose, string code)
    {
        var now = UtcNow();
        var windowStart = now - EmailCodes.LimitWindow;
        var claimed = await db.EmailCodes
            .Where(c => c.UserId == accountId && c.Purpose == purpose
                && c.ExpiresAtUtc > now
                && c.FailedAttempts < EmailCodes.MaxFailedAttempts
                && c.WindowFailedAttempts < EmailCodes.MaxFailedAttemptsPerWindow)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.FailedAttempts, c => c.FailedAttempts + 1)
                    .SetProperty(c => c.WindowFailedAttempts, c => c.WindowFailedAttempts + 1),
                CancellationToken.None)
            .ConfigureAwait(false);

        if (claimed == 0)
        {
            // Sin código utilizable. Si además terminó la ventana, la fila ya no guarda nada útil.
            await db.EmailCodes
                .Where(c => c.UserId == accountId && c.Purpose == purpose
                    && c.ExpiresAtUtc <= now && c.WindowStartedAtUtc <= windowStart)
                .ExecuteDeleteAsync(CancellationToken.None)
                .ConfigureAwait(false);
            LogInvalidCode(accountId, purpose);
            return null;
        }

        var row = await db.EmailCodes
            .AsNoTracking()
            .Where(c => c.UserId == accountId && c.Purpose == purpose)
            .Select(c => new { c.Id, c.CodeHash, c.FailedAttempts, c.WindowFailedAttempts })
            .SingleOrDefaultAsync(CancellationToken.None)
            .ConfigureAwait(false);

        if (row is not null && EmailCodes.HashesMatch(row.CodeHash, EmailCodes.Hash(purpose, accountId, code)))
        {
            return new VerifiedCode(row.Id, row.CodeHash);
        }

        if (row is not null
            && (row.FailedAttempts >= EmailCodes.MaxFailedAttempts
                || row.WindowFailedAttempts >= EmailCodes.MaxFailedAttemptsPerWindow))
        {
            LogCodeExhausted(accountId, purpose);
        }
        else
        {
            LogInvalidCode(accountId, purpose);
        }

        return null;
    }

    /// <summary>
    /// Consume el código (si otra petición lo usó o lo sustituyó antes, no hace nada) y aplica el cambio de contraseña.
    /// <c>LockoutEnd</c> no se toca: un bloqueo manual del operador (docs/procedimiento-reportes.md) sigue vigente y un bloqueo por intentos expira solo.
    /// </summary>
    private async Task<bool> ResetInTransactionAsync(
        Guid accountId, VerifiedCode verified, string passwordHash, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (!await ConsumeCodeAsync(verified, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            var securityStamp = Guid.NewGuid().ToString();
            var concurrencyStamp = Guid.NewGuid().ToString();
            var updated = await db.Users
                .Where(u => u.Id == accountId)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.PasswordHash, passwordHash)
                        .SetProperty(u => u.SecurityStamp, securityStamp)
                        .SetProperty(u => u.ConcurrencyStamp, concurrencyStamp)
                        .SetProperty(u => u.AccessFailedCount, 0)
                        .SetProperty(u => u.EmailConfirmed, true),
                    cancellationToken)
                .ConfigureAwait(false);
            if (updated == 0)
            {
                return false;
            }

            // Los dos tipos de código dejan de valer.
            await db.EmailCodes
                .Where(c => c.UserId == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            // Se cierra la sesión en todos los dispositivos. Una sesión creada en plena carrera con este cambio tampoco
            // renueva: guarda el resumen del sello anterior (ver AuthService.RefreshAsync).
            var now = UtcNow();
            await db.RefreshSessions
                .Where(s => s.UserId == accountId && s.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAtUtc, (DateTime?)now), cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private async Task<bool> ConfirmInTransactionAsync(Guid accountId, VerifiedCode verified, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (!await ConsumeCodeAsync(verified, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            var stamp = Guid.NewGuid().ToString();
            var updated = await db.Users
                .Where(u => u.Id == accountId)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.EmailConfirmed, true)
                        .SetProperty(u => u.ConcurrencyStamp, stamp),
                    cancellationToken)
                .ConfigureAwait(false);
            if (updated == 0)
            {
                return false;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>
    /// Borra la fila solo si sigue teniendo el hash verificado: un reenvío simultáneo que acaba de sustituir el código no
    /// pierde el código recién enviado.
    /// </summary>
    private async Task<bool> ConsumeCodeAsync(VerifiedCode verified, CancellationToken cancellationToken) =>
        await db.EmailCodes
            .Where(c => c.Id == verified.Id && c.CodeHash == verified.CodeHash)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false) > 0;

    private async Task<AccountEmail?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = users.NormalizeEmail(email);
        return await db.Users
            .AsNoTracking()
            .Where(u => u.NormalizedEmail == normalized)
            .Select(u => new AccountEmail(u.Id, u.Email))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    private sealed record AccountEmail(Guid Id, string? Email);

    /// <summary>Código comprobado: su fila y el hash con el que se comprobó (el consumo exige que no haya cambiado).</summary>
    private sealed record VerifiedCode(Guid Id, string CodeHash);

    [LoggerMessage(Level = LogLevel.Information, Message = "Código de correo ({Purpose}) emitido para la cuenta {AccountId}.")]
    private partial void LogCodeIssued(Guid accountId, EmailCodePurpose purpose);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Código de correo ({Purpose}) no enviado a la cuenta {AccountId}: espera entre envíos o topes de la ventana de 1 h.")]
    private partial void LogCodeNotSent(Guid accountId, EmailCodePurpose purpose);

    [LoggerMessage(Level = LogLevel.Information, Message = "Código de correo ({Purpose}) no válido para la cuenta {AccountId}.")]
    private partial void LogInvalidCode(Guid accountId, EmailCodePurpose purpose);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Código de correo ({Purpose}) de la cuenta {AccountId} inservible: intentos agotados (del código o de la ventana de 1 h).")]
    private partial void LogCodeExhausted(Guid accountId, EmailCodePurpose purpose);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Contraseña de la cuenta {AccountId} cambiada con un código; sesiones revocadas.")]
    private partial void LogPasswordReset(Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Correo de la cuenta {AccountId} confirmado.")]
    private partial void LogEmailConfirmed(Guid accountId);
}
