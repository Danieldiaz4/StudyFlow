using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public enum FriendsFailure
{
    None,
    UnknownAccount,
    InvitationInvalid,
    OwnInvitation,
    AlreadyFriends,
    RequestAlreadyPending,
    FriendLimitReached,
    RequestLimitReached,
    RequestNotFound,

    /// <summary>La otra cuenta bloqueó a la propia.</summary>
    BlockedByAccount,

    /// <summary>La propia cuenta bloqueó a la otra.</summary>
    AccountBlocked,

    /// <summary>El dueño del código no acepta solicitudes nuevas.</summary>
    RequestsClosed,

    /// <summary>La otra cuenta no existe o no tiene relación con la propia (indistinguibles: 404).</summary>
    AccountNotFound,

    BlockLimitReached
}

public sealed record FriendsResult<T>(T? Value, FriendsFailure Failure)
    where T : class
{
    public static FriendsResult<T> Success(T value) => new(value, FriendsFailure.None);

    public static FriendsResult<T> Fail(FriendsFailure failure) => new(null, failure);
}

public interface IFriendsService
{
    /// <summary>Crea un código nuevo e invalida el anterior; <c>null</c> si la cuenta no existe.</summary>
    Task<CreateInvitationResponse?> CreateInvitationAsync(Guid accountId, CancellationToken cancellationToken);

    Task<InvitationStatusResponse> GetInvitationAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Idempotente.</summary>
    Task RevokeInvitationAsync(Guid accountId, CancellationToken cancellationToken);

    /// <param name="normalizedCode">Código ya normalizado (<see cref="InvitationCode.Normalize"/>).</param>
    Task<FriendsResult<FriendRequestItem>> CreateRequestAsync(
        Guid accountId, string normalizedCode, CancellationToken cancellationToken);

    Task<FriendRequestsResponse> GetRequestsAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Solo el destinatario. Crea la amistad y borra la solicitud en una transacción.</summary>
    Task<FriendsResult<FriendItem>> AcceptRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken);

    /// <summary>Solo el destinatario; borra la solicitud. <c>false</c> si no existe o no es suya.</summary>
    Task<bool> RejectRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken);

    /// <summary>Solo el emisor; borra la solicitud. <c>false</c> si no existe o no es suya.</summary>
    Task<bool> CancelRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken);

    Task<FriendsResponse> GetFriendsAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Idempotente; cualquiera de los dos puede eliminar la amistad.</summary>
    Task RemoveFriendAsync(Guid accountId, Guid friendId, CancellationToken cancellationToken);

    /// <summary>
    /// Borra el código, las solicitudes (enviadas y recibidas), las amistades y los bloqueos (en ambos sentidos)
    /// de la cuenta, y anonimiza sus reportes hechos y recibidos (FK a <c>null</c>). Es obligatorio antes de
    /// borrar la cuenta: las FK dobles a <c>AspNetUsers</c> no tienen cascada. No abre transacción: el llamador
    /// debe ejecutarlo dentro de la misma transacción que el borrado de la cuenta.
    /// </summary>
    Task DeleteSocialDataAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>
/// Invitaciones por código, solicitudes y amistades. Los duplicados los impiden los índices únicos de la
/// base (una fila de invitación por cuenta, una solicitud y una amistad por pareja ordenada); las
/// comprobaciones previas solo dan el error adecuado en el caso habitual, y las violaciones de unicidad
/// por peticiones simultáneas se traducen al mismo resultado. Los límites de amistades y solicitudes son
/// orientativos: se comprueban contando filas sin bloquearlas, así que N peticiones simultáneas que pasen
/// la comprobación a la vez pueden dejar el total hasta N − 1 por encima del límite.
/// </summary>
public sealed partial class FriendsService(
    AppDbContext db,
    IOptions<FriendsOptions> options,
    TimeProvider timeProvider,
    ILogger<FriendsService> logger) : IFriendsService
{
    /// <summary>Intentos ante colisión de hash con el código de otra cuenta o alta simultánea del mismo dueño.</summary>
    private const int MaxInvitationAttempts = 3;

    private static readonly StringComparer DisplayNameComparer =
        StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true);

    public async Task<CreateInvitationResponse?> CreateInvitationAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var expiresAt = now.AddDays(options.Value.InvitationLifetimeDays);

        for (var attempt = 1; ; attempt++)
        {
            var code = InvitationCode.Generate();
            try
            {
                var stored = await StoreInvitationAsync(accountId, InvitationCode.Hash(code), now, expiresAt, cancellationToken)
                    .ConfigureAwait(false);
                if (!stored)
                {
                    return null;
                }

                LogInvitationCreated(accountId);
                return new CreateInvitationResponse(code, expiresAt);
            }
            catch (Exception ex) when (attempt < MaxInvitationAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // El mismo dueño creó otro código a la vez (el siguiente intento lo sustituye) o el hash ya
                // es de otra cuenta (se genera otro código).
                db.ChangeTracker.Clear();
                LogInvitationConflict(accountId, attempt);
            }
        }
    }

    public async Task<InvitationStatusResponse> GetInvitationAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var expiresAt = await db.Invitations
            .AsNoTracking()
            .Where(i => i.OwnerId == accountId && i.ExpiresAtUtc > now)
            .Select(i => (DateTime?)i.ExpiresAtUtc)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return new InvitationStatusResponse(expiresAt is not null, expiresAt);
    }

    public Task RevokeInvitationAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Invitations.Where(i => i.OwnerId == accountId).ExecuteDeleteAsync(cancellationToken);

    public async Task<FriendsResult<FriendRequestItem>> CreateRequestAsync(
        Guid accountId, string normalizedCode, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var hash = InvitationCode.Hash(normalizedCode);

        // Inexistente, caducado o revocado dan la misma respuesta.
        var owner = await db.Invitations
            .AsNoTracking()
            .Where(i => i.CodeHash == hash && i.ExpiresAtUtc > now)
            .Select(i => new { i.OwnerId, i.Owner!.DisplayName, i.Owner.AcceptsFriendRequests })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (owner is null)
        {
            LogInvitationNotFound(accountId);
            return FriendsResult<FriendRequestItem>.Fail(FriendsFailure.InvitationInvalid);
        }

        if (owner.OwnerId == accountId)
        {
            return FriendsResult<FriendRequestItem>.Fail(FriendsFailure.OwnInvitation);
        }

        var pair = new AccountPair(accountId, owner.OwnerId);
        var failure = await CheckCanRequestAsync(
                accountId, owner.OwnerId, owner.AcceptsFriendRequests, pair, cancellationToken)
            .ConfigureAwait(false);
        if (failure != FriendsFailure.None)
        {
            return FriendsResult<FriendRequestItem>.Fail(failure);
        }

        var request = new FriendRequest
        {
            Id = Guid.CreateVersion7(),
            SenderId = accountId,
            RecipientId = owner.OwnerId,
            UserLowId = pair.LowId,
            UserHighId = pair.HighId,
            CreatedAtUtc = now
        };

        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            var insertFailure = await strategy.ExecuteAsync(
                ct => InsertRequestInTransactionAsync(request, pair, ct),
                cancellationToken).ConfigureAwait(false);
            if (insertFailure != FriendsFailure.None)
            {
                return FriendsResult<FriendRequestItem>.Fail(insertFailure);
            }
        }
        catch (Exception ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Otra solicitud de la misma pareja (en cualquier sentido) se guardó a la vez.
            db.ChangeTracker.Clear();
            return FriendsResult<FriendRequestItem>.Fail(FriendsFailure.RequestAlreadyPending);
        }
        catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // Una de las dos cuentas desapareció mientras tanto.
            db.ChangeTracker.Clear();
            var senderExists = await db.Users.AnyAsync(u => u.Id == accountId, cancellationToken).ConfigureAwait(false);
            return FriendsResult<FriendRequestItem>.Fail(
                senderExists ? FriendsFailure.InvitationInvalid : FriendsFailure.UnknownAccount);
        }

        LogRequestCreated(request.Id, accountId, owner.OwnerId);
        return FriendsResult<FriendRequestItem>.Success(
            new FriendRequestItem(request.Id, owner.OwnerId, owner.DisplayName, request.CreatedAtUtc));
    }

    public async Task<FriendRequestsResponse> GetRequestsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // Defensa adicional: una solicitud que coincidiera con un bloqueo (carrera improbable entre canjear y
        // bloquear) no se muestra; aceptarla tampoco es posible (AcceptInTransactionAsync).
        var incoming = await db.FriendRequests
            .AsNoTracking()
            .Where(r => r.RecipientId == accountId)
            .Where(r => !db.Blocks.Any(b => (b.BlockerId == r.SenderId && b.BlockedId == r.RecipientId)
                || (b.BlockerId == r.RecipientId && b.BlockedId == r.SenderId)))
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new FriendRequestItem(r.Id, r.SenderId, r.Sender!.DisplayName, r.CreatedAtUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var outgoing = await db.FriendRequests
            .AsNoTracking()
            .Where(r => r.SenderId == accountId)
            .Where(r => !db.Blocks.Any(b => (b.BlockerId == r.SenderId && b.BlockedId == r.RecipientId)
                || (b.BlockerId == r.RecipientId && b.BlockedId == r.SenderId)))
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new FriendRequestItem(r.Id, r.RecipientId, r.Recipient!.DisplayName, r.CreatedAtUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new FriendRequestsResponse(incoming, outgoing);
    }

    public async Task<FriendsResult<FriendItem>> AcceptRequestAsync(
        Guid accountId, Guid requestId, CancellationToken cancellationToken)
    {
        // Lectura fuera de la transacción: dentro, la primera sentencia es el DELETE que reclama la solicitud
        // (con SQLite, leer antes de escribir en dos transacciones simultáneas acaba en bloqueo mutuo).
        var request = await db.FriendRequests
            .AsNoTracking()
            .Where(r => r.Id == requestId && r.RecipientId == accountId)
            .Select(r => new { r.SenderId, r.Sender!.DisplayName })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (request is null)
        {
            return FriendsResult<FriendItem>.Fail(FriendsFailure.RequestNotFound);
        }

        var pair = new AccountPair(request.SenderId, accountId);
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            var outcome = await strategy.ExecuteAsync(
                ct => AcceptInTransactionAsync(accountId, requestId, request.SenderId, pair, ct),
                cancellationToken).ConfigureAwait(false);

            return outcome.Failure == FriendsFailure.None
                ? FriendsResult<FriendItem>.Success(new FriendItem(request.SenderId, request.DisplayName, outcome.SinceUtc))
                : FriendsResult<FriendItem>.Fail(outcome.Failure);
        }
        catch (Exception ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // La amistad apareció a la vez por otra vía (solicitud creada mientras se aceptaba otra): la
            // solicitud sobra y la amistad ya existe.
            db.ChangeTracker.Clear();
            await DeleteIncomingRequestAsync(accountId, requestId, cancellationToken).ConfigureAwait(false);
            var existing = await FindFriendshipSinceAsync(pair, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Violación de unicidad al aceptar sin amistad existente.", ex);
            return FriendsResult<FriendItem>.Success(new FriendItem(request.SenderId, request.DisplayName, existing));
        }
    }

    public async Task<bool> RejectRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken) =>
        await DeleteIncomingRequestAsync(accountId, requestId, cancellationToken).ConfigureAwait(false) > 0;

    public async Task<bool> CancelRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken) =>
        await db.FriendRequests
            .Where(r => r.Id == requestId && r.SenderId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false) > 0;

    public async Task<FriendsResponse> GetFriendsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // Dos ramas para aprovechar los índices (clave por UserLowId e índice por UserHighId).
        var asLow = db.Friendships
            .Where(f => f.UserLowId == accountId)
            .Select(f => new { AccountId = f.UserHighId, f.UserHigh!.DisplayName, f.CreatedAtUtc });
        var asHigh = db.Friendships
            .Where(f => f.UserHighId == accountId)
            .Select(f => new { AccountId = f.UserLowId, f.UserLow!.DisplayName, f.CreatedAtUtc });

        var rows = await asLow.Concat(asHigh)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Orden en memoria (como mucho MaxFriends filas): igual en SQL Server y SQLite, sin depender de la intercalación.
        var friends = rows
            .OrderBy(r => r.DisplayName, DisplayNameComparer)
            .ThenBy(r => r.AccountId)
            .Select(r => new FriendItem(r.AccountId, r.DisplayName, r.CreatedAtUtc))
            .ToList();

        return new FriendsResponse(friends);
    }

    public async Task RemoveFriendAsync(Guid accountId, Guid friendId, CancellationToken cancellationToken)
    {
        if (friendId == accountId)
        {
            return;
        }

        var pair = new AccountPair(accountId, friendId);
        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(
            ct => RemoveFriendshipInTransactionAsync(pair, ct),
            cancellationToken).ConfigureAwait(false);

        if (deleted > 0)
        {
            LogFriendshipRemoved(accountId, friendId);
        }
    }

    /// <summary>
    /// Borra la amistad y cualquier solicitud pendiente de la pareja (en cualquier sentido) a la vez, para no
    /// dejar una solicitud colgada que, aceptada más tarde, resucitaría la amistad, y las reacciones de cada uno
    /// sobre las publicaciones del otro. Devuelve las amistades borradas.
    /// </summary>
    private async Task<int> RemoveFriendshipInTransactionAsync(AccountPair pair, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await db.FriendRequests
                .Where(r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            var deleted = await db.Friendships
                .Where(f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            // Sin amistad no queda acceso a las publicaciones del otro: se retiran las reacciones cruzadas.
            await SocialQueries.DeleteCrossReactionsAsync(db, pair.LowId, pair.HighId, cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted;
        }
    }

    public async Task DeleteSocialDataAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await db.Blocks
            .Where(b => b.BlockerId == accountId || b.BlockedId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        // Los reportes se conservan para su revisión; queda la instantánea del nombre del reportado.
        await db.Reports
            .Where(r => r.ReporterId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReporterId, (Guid?)null), cancellationToken)
            .ConfigureAwait(false);
        await db.Reports
            .Where(r => r.ReportedId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReportedId, (Guid?)null), cancellationToken)
            .ConfigureAwait(false);
        await db.FriendRequests
            .Where(r => r.SenderId == accountId || r.RecipientId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await db.Friendships
            .Where(f => f.UserLowId == accountId || f.UserHighId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await RevokeInvitationAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sustituye el código de la cuenta o crea la fila. Devuelve <c>false</c> si la cuenta no existe.
    /// Una alta simultánea del mismo dueño o un hash repetido lanzan una violación de unicidad.
    /// </summary>
    private async Task<bool> StoreInvitationAsync(
        Guid accountId, byte[] codeHash, DateTime now, DateTime expiresAt, CancellationToken cancellationToken)
    {
        var updated = await db.Invitations
            .Where(i => i.OwnerId == accountId)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.CodeHash, codeHash)
                    .SetProperty(i => i.CreatedAtUtc, now)
                    .SetProperty(i => i.ExpiresAtUtc, expiresAt),
                cancellationToken)
            .ConfigureAwait(false);

        if (updated > 0)
        {
            return true;
        }

        db.Invitations.Add(new Invitation
        {
            OwnerId = accountId,
            CodeHash = codeHash,
            CreatedAtUtc = now,
            ExpiresAtUtc = expiresAt
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Comprobación previa (sin transacción) para dar el error adecuado en el caso habitual. Orden: bloqueo
    /// (propio y después ajeno), solicitud pendiente, amistad existente, solicitudes cerradas del dueño, límite de
    /// amistades, límite de solicitudes.
    /// <para>
    /// La solicitud pendiente se mira antes que la amistad: aceptar borra la solicitud y crea la amistad en una
    /// sola transacción, así que en READ COMMITTED, si esta lectura ya no ve la solicitud, la siguiente ve la
    /// amistad. En el orden inverso, un accept confirmado entre las dos lecturas dejaba pasar una solicitud
    /// entre amigos. La ventana que queda (otra solicitud de la pareja creada y aceptada entre esta comprobación
    /// y el insert) la cierra <see cref="InsertRequestInTransactionAsync"/>.
    /// </para>
    /// </summary>
    private async Task<FriendsFailure> CheckCanRequestAsync(
        Guid accountId, Guid ownerId, bool ownerAcceptsRequests, AccountPair pair, CancellationToken cancellationToken)
    {
        var block = await SocialQueries.GetBlockDirectionAsync(db, accountId, ownerId, cancellationToken)
            .ConfigureAwait(false);
        if (block != BlockDirection.None)
        {
            return ToFailure(block);
        }

        if (await HasPendingRequestAsync(pair, cancellationToken).ConfigureAwait(false))
        {
            return FriendsFailure.RequestAlreadyPending;
        }

        if (await FindFriendshipSinceAsync(pair, cancellationToken).ConfigureAwait(false) is not null)
        {
            return FriendsFailure.AlreadyFriends;
        }

        if (!ownerAcceptsRequests)
        {
            return FriendsFailure.RequestsClosed;
        }

        if (await IsAtFriendLimitAsync(accountId, ownerId, cancellationToken).ConfigureAwait(false))
        {
            return FriendsFailure.FriendLimitReached;
        }

        var outgoing = await db.FriendRequests
            .CountAsync(r => r.SenderId == accountId, cancellationToken)
            .ConfigureAwait(false);
        return outgoing >= options.Value.MaxPendingOutgoingRequests
            ? FriendsFailure.RequestLimitReached
            : FriendsFailure.None;
    }

    /// <summary>
    /// Inserta la solicitud y, en la misma transacción, comprueba que la pareja no sea ya amiga ni tenga un
    /// bloqueo en cualquier sentido; si lo hay, no confirma y devuelve el fallo. Primero se escribe y después se
    /// lee: la fila nueva ocupa la clave única de la pareja, así que un accept simultáneo (que borra una
    /// solicitud de esa misma clave) queda serializado con este insert y su amistad es visible en la lectura
    /// posterior; en SQLite, escribir primero evita el bloqueo mutuo entre transacciones. Un bloqueo confirmado
    /// antes de la lectura también se ve; la ventana restante (bloqueo y solicitud confirmados a la vez) la cubren
    /// el filtro de <see cref="GetRequestsAsync"/> y la comprobación de <see cref="AcceptInTransactionAsync"/>.
    /// Las violaciones de unicidad o de FK se propagan al llamador.
    /// </summary>
    private async Task<FriendsFailure> InsertRequestInTransactionAsync(
        FriendRequest request, AccountPair pair, CancellationToken cancellationToken)
    {
        // Cada intento de la estrategia de ejecución empieza limpio.
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            db.FriendRequests.Add(request);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            FriendsFailure failure;
            if (await FindFriendshipSinceAsync(pair, cancellationToken).ConfigureAwait(false) is not null)
            {
                failure = FriendsFailure.AlreadyFriends;
            }
            else
            {
                var block = await SocialQueries
                    .GetBlockDirectionAsync(db, request.SenderId, request.RecipientId, cancellationToken)
                    .ConfigureAwait(false);
                failure = ToFailure(block);
            }

            if (failure != FriendsFailure.None)
            {
                // Sin Commit: la solicitud se descarta.
                db.ChangeTracker.Clear();
                return failure;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return FriendsFailure.None;
        }
    }

    private static FriendsFailure ToFailure(BlockDirection block) => block switch
    {
        BlockDirection.BlockedByMe => FriendsFailure.AccountBlocked,
        BlockDirection.BlockedMe => FriendsFailure.BlockedByAccount,
        _ => FriendsFailure.None
    };

    private Task<bool> HasPendingRequestAsync(AccountPair pair, CancellationToken cancellationToken) =>
        db.FriendRequests.AnyAsync(r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId, cancellationToken);

    private async Task<AcceptOutcome> AcceptInTransactionAsync(
        Guid accountId, Guid requestId, Guid senderId, AccountPair pair, CancellationToken cancellationToken)
    {
        // Cada intento de la estrategia de ejecución empieza limpio.
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            // Reclama la solicitud: si se aceptó, rechazó o canceló a la vez, ya no se borra nada.
            if (await DeleteIncomingRequestAsync(accountId, requestId, cancellationToken).ConfigureAwait(false) == 0)
            {
                return AcceptOutcome.Fail(FriendsFailure.RequestNotFound);
            }

            // Un bloqueo confirmado a la vez (en cualquier sentido) impide la amistad: la solicitud se descarta
            // (se confirma su borrado) y se responde como si ya no existiera.
            if (await SocialQueries.GetBlockDirectionAsync(db, accountId, senderId, cancellationToken)
                    .ConfigureAwait(false) != BlockDirection.None)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return AcceptOutcome.Fail(FriendsFailure.RequestNotFound);
            }

            if (await FindFriendshipSinceAsync(pair, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return AcceptOutcome.Success(existing);
            }

            if (await IsAtFriendLimitAsync(accountId, senderId, cancellationToken).ConfigureAwait(false))
            {
                // Sin Commit: la solicitud se conserva.
                return AcceptOutcome.Fail(FriendsFailure.FriendLimitReached);
            }

            var since = UtcNow();
            db.Friendships.Add(new Friendship { UserLowId = pair.LowId, UserHighId = pair.HighId, CreatedAtUtc = since });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            LogRequestAccepted(requestId, senderId, accountId);
            return AcceptOutcome.Success(since);
        }
    }

    private Task<int> DeleteIncomingRequestAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken) =>
        db.FriendRequests
            .Where(r => r.Id == requestId && r.RecipientId == accountId)
            .ExecuteDeleteAsync(cancellationToken);

    private Task<DateTime?> FindFriendshipSinceAsync(AccountPair pair, CancellationToken cancellationToken) =>
        db.Friendships
            .AsNoTracking()
            .Where(f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId)
            .Select(f => (DateTime?)f.CreatedAtUtc)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> IsAtFriendLimitAsync(Guid first, Guid second, CancellationToken cancellationToken)
    {
        var max = options.Value.MaxFriends;
        return await CountFriendsAsync(first, cancellationToken).ConfigureAwait(false) >= max
            || await CountFriendsAsync(second, cancellationToken).ConfigureAwait(false) >= max;
    }

    private Task<int> CountFriendsAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Friendships.CountAsync(f => f.UserLowId == accountId || f.UserHighId == accountId, cancellationToken);

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>Resultado de la transacción de aceptar: fecha de la amistad o el motivo del fallo.</summary>
    private readonly record struct AcceptOutcome(DateTime SinceUtc, FriendsFailure Failure)
    {
        public static AcceptOutcome Success(DateTime since) => new(since, FriendsFailure.None);

        public static AcceptOutcome Fail(FriendsFailure failure) => new(default, failure);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Código de invitación creado para la cuenta {AccountId}.")]
    private partial void LogInvitationCreated(Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Conflicto al guardar el código de invitación de la cuenta {AccountId} (intento {Attempt}); se reintenta.")]
    private partial void LogInvitationConflict(Guid accountId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "La cuenta {AccountId} canjeó un código de invitación no válido.")]
    private partial void LogInvitationNotFound(Guid accountId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Solicitud de amistad {RequestId} creada de {SenderId} a {RecipientId}.")]
    private partial void LogRequestCreated(Guid requestId, Guid senderId, Guid recipientId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Solicitud de amistad {RequestId} de {SenderId} aceptada por {RecipientId}.")]
    private partial void LogRequestAccepted(Guid requestId, Guid senderId, Guid recipientId);

    [LoggerMessage(Level = LogLevel.Information, Message = "La cuenta {AccountId} eliminó la amistad con {FriendId}.")]
    private partial void LogFriendshipRemoved(Guid accountId, Guid friendId);
}
