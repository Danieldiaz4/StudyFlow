using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>Sentido de un bloqueo entre dos cuentas, visto desde la primera.</summary>
internal enum BlockDirection
{
    None,

    /// <summary>La cuenta propia bloqueó a la otra.</summary>
    BlockedByMe,

    /// <summary>La otra cuenta bloqueó a la propia.</summary>
    BlockedMe
}

/// <summary>Consultas compartidas por <see cref="FriendsService"/>, <see cref="SafetyService"/> y <see cref="SharingService"/>.</summary>
internal static class SocialQueries
{
    /// <summary>Si las dos cuentas son amigas o tienen una solicitud pendiente (en cualquier sentido).</summary>
    public static async Task<bool> HasRelationAsync(AppDbContext db, AccountPair pair, CancellationToken cancellationToken) =>
        await db.Friendships
            .AnyAsync(f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId, cancellationToken)
            .ConfigureAwait(false)
        || await db.FriendRequests
            .AnyAsync(r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Bloqueo entre <paramref name="accountId"/> y <paramref name="otherId"/>. Si hay en los dos sentidos,
    /// prevalece el propio (<see cref="BlockDirection.BlockedByMe"/>): es el que la cuenta puede deshacer.
    /// </summary>
    public static async Task<BlockDirection> GetBlockDirectionAsync(
        AppDbContext db, Guid accountId, Guid otherId, CancellationToken cancellationToken)
    {
        var blockers = await db.Blocks
            .AsNoTracking()
            .Where(b => (b.BlockerId == accountId && b.BlockedId == otherId)
                || (b.BlockerId == otherId && b.BlockedId == accountId))
            .Select(b => b.BlockerId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (blockers.Contains(accountId))
        {
            return BlockDirection.BlockedByMe;
        }

        return blockers.Count > 0 ? BlockDirection.BlockedMe : BlockDirection.None;
    }

    /// <summary>
    /// Si <paramref name="accountId"/> puede ver lo publicado por <paramref name="otherId"/>: amistad actual y ningún
    /// bloqueo en cualquier sentido. La propia cuenta no cuenta (el llamador trata ese caso).
    /// </summary>
    public static async Task<bool> IsVisibleFriendAsync(
        AppDbContext db, Guid accountId, Guid otherId, CancellationToken cancellationToken)
    {
        if (accountId == otherId)
        {
            return false;
        }

        var pair = new AccountPair(accountId, otherId);
        return await db.Friendships
                .AnyAsync(f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId, cancellationToken)
                .ConfigureAwait(false)
            && await GetBlockDirectionAsync(db, accountId, otherId, cancellationToken).ConfigureAwait(false)
                == BlockDirection.None;
    }

    /// <summary>
    /// Borra las reacciones de cada cuenta sobre las publicaciones de la otra (al eliminar la amistad o bloquear).
    /// No abre transacción: el llamador la ejecuta dentro de la suya.
    /// </summary>
    public static Task<int> DeleteCrossReactionsAsync(
        AppDbContext db, Guid first, Guid second, CancellationToken cancellationToken) =>
        db.PostReactions
            .Where(r => (r.UserId == first && db.SharedPosts.Any(p => p.Id == r.PostId && p.AuthorId == second))
                || (r.UserId == second && db.SharedPosts.Any(p => p.Id == r.PostId && p.AuthorId == first)))
            .ExecuteDeleteAsync(cancellationToken);
}
