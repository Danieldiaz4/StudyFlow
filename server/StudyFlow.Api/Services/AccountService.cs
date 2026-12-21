using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

public enum DeleteAccountResult
{
    Deleted,

    /// <summary>La cuenta ya no existe (token de una cuenta borrada).</summary>
    UnknownAccount,

    InvalidPassword,

    /// <summary>Bloqueada por intentos fallidos (o por moderación).</summary>
    LockedOut
}

public interface IAccountService
{
    Task<MeResponse?> GetAsync(Guid accountId, CancellationToken cancellationToken);

    Task<MeResponse?> UpdateDisplayNameAsync(Guid accountId, string displayName, CancellationToken cancellationToken);

    /// <summary><c>null</c> si la cuenta no existe.</summary>
    Task<PrivacyResponse?> GetPrivacyAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Actualiza la privacidad; <paramref name="autoShareAchievements"/> y <paramref name="autoShareWeeklyGoals"/>
    /// <c>null</c> = sin cambio. <c>null</c> si la cuenta no existe.
    /// </summary>
    Task<PrivacyResponse?> UpdatePrivacyAsync(
        Guid accountId,
        bool acceptsFriendRequests,
        bool? autoShareAchievements,
        bool? autoShareWeeklyGoals,
        CancellationToken cancellationToken);

    /// <summary>
    /// Verifica la contraseña (un fallo cuenta para el bloqueo por intentos) y borra la cuenta de forma
    /// irreversible: en una transacción, sus datos de retos (bajas y anonimización en los consolidados), sus salas
    /// (sale de ellas y, si organizaba una abierta, termina), sus
    /// publicaciones, vitrina y reacciones, sus datos sociales (los reportes
    /// se anonimizan), sus sesiones de refresco, sus códigos de correo y la cuenta.
    /// </summary>
    Task<DeleteAccountResult> DeleteAccountAsync(Guid accountId, string password, CancellationToken cancellationToken);
}

/// <summary>Perfil, privacidad y eliminación de la cuenta autenticada.</summary>
public sealed partial class AccountService(
    AppDbContext db,
    UserManager<AppUser> users,
    IPasswordHasher<AppUser> passwordHasher,
    IFriendsService friends,
    ISharingService sharing,
    IChallengesService challenges,
    IRoomsService rooms,
    TimeProvider timeProvider,
    ILogger<AccountService> logger) : IAccountService
{
    public Task<MeResponse?> GetAsync(Guid accountId, CancellationToken cancellationToken) =>
        QueryMeAsync(db, accountId, cancellationToken);

    /// <summary>Perfil de la cuenta (compartido con <see cref="EmailCodeService"/>); <c>null</c> si no existe.</summary>
    internal static Task<MeResponse?> QueryMeAsync(AppDbContext db, Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => new MeResponse(u.Id, u.Email ?? string.Empty, u.DisplayName, u.EmailConfirmed))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Actualiza solo el nombre visible con una sentencia atómica. <c>UserManager.UpdateAsync</c> reescribiría
    /// la fila completa y competiría con el contador de accesos fallidos (que se actualiza en paralelo).
    /// </summary>
    public async Task<MeResponse?> UpdateDisplayNameAsync(
        Guid accountId, string displayName, CancellationToken cancellationToken)
    {
        var stamp = Guid.NewGuid().ToString();
        var updated = await db.Users
            .Where(u => u.Id == accountId)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.DisplayName, displayName)
                    .SetProperty(u => u.ConcurrencyStamp, stamp),
                cancellationToken)
            .ConfigureAwait(false);

        return updated == 0 ? null : await GetAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    public Task<PrivacyResponse?> GetPrivacyAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => new PrivacyResponse(u.AcceptsFriendRequests, u.AutoShareAchievements, u.AutoShareWeeklyGoals))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Sentencia atómica, por el mismo motivo que <see cref="UpdateDisplayNameAsync"/>.</summary>
    public async Task<PrivacyResponse?> UpdatePrivacyAsync(
        Guid accountId,
        bool acceptsFriendRequests,
        bool? autoShareAchievements,
        bool? autoShareWeeklyGoals,
        CancellationToken cancellationToken)
    {
        var stamp = Guid.NewGuid().ToString();
        var updated = await db.Users
            .Where(u => u.Id == accountId)
            .ExecuteUpdateAsync(s =>
                {
                    s.SetProperty(u => u.AcceptsFriendRequests, acceptsFriendRequests);
                    s.SetProperty(u => u.ConcurrencyStamp, stamp);
                    if (autoShareAchievements is { } achievements)
                    {
                        s.SetProperty(u => u.AutoShareAchievements, achievements);
                    }

                    if (autoShareWeeklyGoals is { } weeklyGoals)
                    {
                        s.SetProperty(u => u.AutoShareWeeklyGoals, weeklyGoals);
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        return updated == 0 ? null : await GetPrivacyAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DeleteAccountResult> DeleteAccountAsync(
        Guid accountId, string password, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(accountId.ToString()).ConfigureAwait(false);
        if (user is null)
        {
            return DeleteAccountResult.UnknownAccount;
        }

        if (AccountLockout.IsLockedOut(user.LockoutEnabled, user.LockoutEnd, timeProvider))
        {
            LogDeletionLockedOut(accountId);
            return DeleteAccountResult.LockedOut;
        }

        // A partir de aquí la cuenta solo se modifica con sentencias atómicas (ver AuthService.LoginAsync); el rehash, si
        // hace falta, no cambia el sello (AccountPassword).
        db.Entry(user).State = EntityState.Detached;
        var passwordValid = await AccountPassword.VerifyAsync(db, passwordHasher, user, password).ConfigureAwait(false)
            is not null;

        if (!passwordValid)
        {
            if (await AccountLockout.RegisterFailedAccessAsync(db, users.Options.Lockout, timeProvider, accountId)
                    .ConfigureAwait(false))
            {
                LogDeletionLockedOut(accountId);
                return DeleteAccountResult.LockedOut;
            }

            LogDeletionInvalidPassword(accountId);
            return DeleteAccountResult.InvalidPassword;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(
            ct => DeleteInTransactionAsync(accountId, ct),
            cancellationToken).ConfigureAwait(false);

        if (!deleted)
        {
            return DeleteAccountResult.UnknownAccount;
        }

        LogAccountDeleted(accountId);
        return DeleteAccountResult.Deleted;
    }

    /// <summary>
    /// La primera sentencia escribe la fila de la cuenta (nuevo <c>SecurityStamp</c>): en SQL Server retiene su
    /// bloqueo hasta el final, así que una solicitud, bloqueo o reporte simultáneo que la referencie espera a la
    /// confirmación y falla por FK en lugar de impedir el borrado; en SQLite la primera escritura ya serializa.
    /// Las sesiones de refresco y los códigos de correo se borran explícitamente aunque la FK tenga cascada. Devuelve <c>false</c> si la
    /// cuenta ya no existía.
    /// </summary>
    private async Task<bool> DeleteInTransactionAsync(Guid accountId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var stamp = Guid.NewGuid().ToString();
            var claimed = await db.Users
                .Where(u => u.Id == accountId)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(u => u.SecurityStamp, stamp)
                        .SetProperty(u => u.ConcurrencyStamp, stamp),
                    cancellationToken)
                .ConfigureAwait(false);
            if (claimed == 0)
            {
                return false;
            }

            // Retos: contribuciones y filas de participante (FK sin cascada); antes que las amistades, porque la baja
            // no depende de ellas.
            await challenges.DeleteChallengeDataAsync(accountId, cancellationToken).ConfigureAwait(false);
            // Salas: sale de todas (si organizaba una abierta, termina con organizer_left) y sus filas se borran.
            await rooms.DeleteRoomDataAsync(accountId, cancellationToken).ConfigureAwait(false);
            // Antes que los datos sociales: las reacciones tienen FK sin cascada a la cuenta.
            await sharing.DeleteSharingDataAsync(accountId, cancellationToken).ConfigureAwait(false);
            await friends.DeleteSocialDataAsync(accountId, cancellationToken).ConfigureAwait(false);
            await db.RefreshSessions
                .Where(s => s.UserId == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            await db.EmailCodes
                .Where(c => c.UserId == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            await db.Users
                .Where(u => u.Id == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cuenta {AccountId} eliminada por su titular.")]
    private partial void LogAccountDeleted(Guid accountId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Contraseña incorrecta al intentar eliminar la cuenta {AccountId}.")]
    private partial void LogDeletionInvalidPassword(Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Eliminación de la cuenta {AccountId} rechazada: bloqueada por intentos fallidos.")]
    private partial void LogDeletionLockedOut(Guid accountId);
}
