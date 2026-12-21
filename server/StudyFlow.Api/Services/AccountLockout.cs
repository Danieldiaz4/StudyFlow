using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>
/// Bloqueo por intentos fallidos compartido por el acceso (<see cref="AuthService"/>) y la eliminación de cuenta
/// (<see cref="AccountService"/>): ambos cuentan en el mismo contador de Identity.
/// </summary>
internal static class AccountLockout
{
    public static bool IsLockedOut(bool lockoutEnabled, DateTimeOffset? lockoutEnd, TimeProvider timeProvider) =>
        lockoutEnabled && lockoutEnd is { } end && end > timeProvider.GetUtcNow();

    /// <summary>
    /// Cuenta un fallo y bloquea al alcanzar el máximo en una sola sentencia UPDATE: los fallos simultáneos
    /// no se pierden (no hay lectura-modificación-escritura con <c>ConcurrencyStamp</c>). Todas las
    /// expresiones SET leen los valores previos de la fila (SQL Server y SQLite). Igual que Identity, al
    /// bloquear se reinicia el contador. Devuelve si la cuenta queda bloqueada.
    /// No usa el token de la petición: un cliente que aborta tras enviar una contraseña errónea no debe
    /// librarse de que el fallo cuente para el bloqueo.
    /// </summary>
    public static async Task<bool> RegisterFailedAccessAsync(
        AppDbContext db, LockoutOptions lockout, TimeProvider timeProvider, Guid userId)
    {
        var maxAttempts = lockout.MaxFailedAccessAttempts;
        DateTimeOffset? lockoutEnd = timeProvider.GetUtcNow().Add(lockout.DefaultLockoutTimeSpan);
        var stamp = Guid.NewGuid().ToString();

        await db.Users
            .Where(u => u.Id == userId && u.LockoutEnabled)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.LockoutEnd, u => u.AccessFailedCount + 1 >= maxAttempts ? lockoutEnd : u.LockoutEnd)
                    .SetProperty(u => u.AccessFailedCount, u => u.AccessFailedCount + 1 >= maxAttempts ? 0 : u.AccessFailedCount + 1)
                    .SetProperty(u => u.ConcurrencyStamp, stamp),
                CancellationToken.None)
            .ConfigureAwait(false);

        var state = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.LockoutEnabled, u.LockoutEnd })
            .SingleOrDefaultAsync(CancellationToken.None)
            .ConfigureAwait(false);

        return state is not null && IsLockedOut(state.LockoutEnabled, state.LockoutEnd, timeProvider);
    }
}
