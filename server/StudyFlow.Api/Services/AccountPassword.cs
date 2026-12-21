using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>
/// Verificación de la contraseña compartida por el acceso (<see cref="AuthService"/>) y la eliminación de cuenta
/// (<see cref="AccountService"/>). No usa <c>UserManager.CheckPasswordAsync</c>: cuando el hash necesita rehacerse,
/// Identity llama a <c>UpdatePasswordHash</c>, que cambia también el <c>SecurityStamp</c>, y eso cerraría la sesión en
/// los demás dispositivos (tokens de acceso con <c>sst</c> y sesiones con <c>SecurityStampDigest</c>).
/// </summary>
internal static class AccountPassword
{
    /// <summary>
    /// Verifica <paramref name="password"/> contra el hash cargado. Si hace falta rehacerlo, guarda solo el hash nuevo con
    /// una sentencia condicionada al anterior (sin tocar el sello); si otra petición lo cambió antes, se conserva el
    /// verificado. Devuelve el hash vigente tras la verificación, o <c>null</c> si la contraseña no es correcta. Sin el
    /// token de la petición: la contraseña ya se verificó y el rehash no debe quedar a medias.
    /// </summary>
    public static async Task<string?> VerifyAsync(
        AppDbContext db, IPasswordHasher<AppUser> hasher, AppUser user, string password)
    {
        var storedHash = user.PasswordHash;
        if (string.IsNullOrEmpty(storedHash))
        {
            return null;
        }

        var result = hasher.VerifyHashedPassword(user, storedHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            return null;
        }

        if (result != PasswordVerificationResult.SuccessRehashNeeded)
        {
            return storedHash;
        }

        var rehashed = hasher.HashPassword(user, password);
        var stamp = Guid.NewGuid().ToString();
        var saved = await db.Users
            .Where(u => u.Id == user.Id && u.PasswordHash == storedHash)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.PasswordHash, rehashed)
                    .SetProperty(u => u.ConcurrencyStamp, stamp),
                CancellationToken.None)
            .ConfigureAwait(false);

        return saved > 0 ? rehashed : storedHash;
    }

    /// <summary>
    /// Tras verificar, comprueba que el hash de la base sigue siendo el verificado (o el rehecho). Si cambió (un
    /// restablecimiento o un rehash simultáneo), vuelve a verificar contra el actual: un rehash ajeno de la misma
    /// contraseña se acepta y un restablecimiento a otra contraseña se rechaza.
    /// </summary>
    public static bool StillValid(
        IPasswordHasher<AppUser> hasher, AppUser user, string verifiedHash, string? currentHash, string password)
    {
        if (string.Equals(currentHash, verifiedHash, StringComparison.Ordinal))
        {
            return true;
        }

        return !string.IsNullOrEmpty(currentHash)
            && hasher.VerifyHashedPassword(user, currentHash, password) != PasswordVerificationResult.Failed;
    }
}
