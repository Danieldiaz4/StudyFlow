using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public interface ISafetyService
{
    /// <summary>Cuentas bloqueadas por <paramref name="accountId"/>, más recientes primero.</summary>
    Task<BlocksResponse> GetBlockedAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Bloquea a <paramref name="targetId"/> si hay relación actual (amistad o solicitud pendiente en cualquier
    /// sentido); si no, o si es la propia cuenta, <see cref="FriendsFailure.AccountNotFound"/>. Idempotente: si ya
    /// estaba bloqueada devuelve el bloqueo existente. Borra la amistad y las solicitudes de la pareja en la
    /// misma transacción.
    /// </summary>
    Task<FriendsResult<BlockedItem>> BlockAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken);

    /// <summary>Idempotente; no restaura la amistad.</summary>
    Task UnblockAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken);

    /// <summary>
    /// Reporta a <paramref name="targetId"/> si hay relación actual o la cuenta lo tiene bloqueado; si no,
    /// <see cref="FriendsFailure.AccountNotFound"/>. Si ya hay un reporte abierto del mismo emisor sobre la misma
    /// cuenta no se duplica (éxito).
    /// </summary>
    /// <param name="reason">Uno de <see cref="ReportReasons"/> (ya validado).</param>
    /// <param name="comment">Ya normalizado; obligatorio con <see cref="ReportReasons.Other"/>.</param>
    Task<FriendsFailure> ReportAsync(
        Guid accountId, Guid targetId, string reason, string? comment, CancellationToken cancellationToken);
}

/// <summary>
/// Bloqueos y reportes. El bloqueo se guarda y, en la misma transacción, se borran la amistad y las solicitudes
/// de la pareja; esos borrados confirman que la relación sigue existiendo (si no borran nada, no se confirma).
/// El límite de bloqueos es orientativo, como los de <see cref="FriendsService"/>.
/// </summary>
public sealed partial class SafetyService(
    AppDbContext db,
    IOptions<FriendsOptions> options,
    IRoomsService rooms,
    TimeProvider timeProvider,
    ILogger<SafetyService> logger) : ISafetyService
{
    public async Task<BlocksResponse> GetBlockedAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var blocked = await db.Blocks
            .AsNoTracking()
            .Where(b => b.BlockerId == accountId)
            .OrderByDescending(b => b.CreatedAtUtc)
            .ThenBy(b => b.BlockedId)
            .Select(b => new BlockedItem(b.BlockedId, b.Blocked!.DisplayName, b.CreatedAtUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new BlocksResponse(blocked);
    }

    public async Task<FriendsResult<BlockedItem>> BlockAsync(
        Guid accountId, Guid targetId, CancellationToken cancellationToken)
    {
        if (targetId == accountId)
        {
            return FriendsResult<BlockedItem>.Fail(FriendsFailure.AccountNotFound);
        }

        if (await FindBlockAsync(accountId, targetId, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return FriendsResult<BlockedItem>.Success(existing);
        }

        var pair = new AccountPair(accountId, targetId);
        var displayName = await FindDisplayNameAsync(targetId, cancellationToken).ConfigureAwait(false);
        if (displayName is null
            || !await SocialQueries.HasRelationAsync(db, pair, cancellationToken).ConfigureAwait(false))
        {
            return FriendsResult<BlockedItem>.Fail(FriendsFailure.AccountNotFound);
        }

        var count = await db.Blocks.CountAsync(b => b.BlockerId == accountId, cancellationToken).ConfigureAwait(false);
        if (count >= options.Value.MaxBlocks)
        {
            return FriendsResult<BlockedItem>.Fail(FriendsFailure.BlockLimitReached);
        }

        var block = new Block { BlockerId = accountId, BlockedId = targetId, CreatedAtUtc = UtcNow() };
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            var stored = await strategy.ExecuteAsync(
                ct => InsertBlockInTransactionAsync(block, pair, ct),
                cancellationToken).ConfigureAwait(false);
            if (!stored)
            {
                return FriendsResult<BlockedItem>.Fail(FriendsFailure.AccountNotFound);
            }
        }
        catch (Exception ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // El mismo bloqueo se guardó a la vez: se devuelve el existente.
            db.ChangeTracker.Clear();
            var concurrent = await FindBlockAsync(accountId, targetId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Violación de unicidad al bloquear sin bloqueo existente.", ex);
            return FriendsResult<BlockedItem>.Success(concurrent);
        }
        catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // Una de las dos cuentas desapareció mientras tanto.
            db.ChangeTracker.Clear();
            return FriendsResult<BlockedItem>.Fail(await GetMissingAccountFailureAsync(accountId, cancellationToken)
                .ConfigureAwait(false));
        }

        LogBlocked(accountId, targetId);
        return FriendsResult<BlockedItem>.Success(new BlockedItem(targetId, displayName, block.CreatedAtUtc));
    }

    public async Task UnblockAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken)
    {
        if (targetId == accountId)
        {
            return;
        }

        var pair = new AccountPair(accountId, targetId);
        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(
            ct => DeleteBlockInTransactionAsync(accountId, targetId, pair, ct),
            cancellationToken).ConfigureAwait(false);

        if (deleted > 0)
        {
            LogUnblocked(accountId, targetId);
        }
    }

    /// <summary>
    /// Borra el bloqueo y, en la misma transacción, cualquier solicitud de la pareja. Con un bloqueo vigente no puede
    /// existir una solicitud legítima, pero bajo RCSI un bloqueo y un canje simultáneos pueden dejar una huérfana
    /// (oculta mientras dura el bloqueo); así no reaparece al desbloquear.
    /// </summary>
    private async Task<int> DeleteBlockInTransactionAsync(
        Guid accountId, Guid targetId, AccountPair pair, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var deleted = await db.Blocks
                .Where(b => b.BlockerId == accountId && b.BlockedId == targetId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (deleted > 0)
            {
                await db.FriendRequests
                    .Where(r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId)
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted;
        }
    }

    public async Task<FriendsFailure> ReportAsync(
        Guid accountId, Guid targetId, string reason, string? comment, CancellationToken cancellationToken)
    {
        if (targetId == accountId)
        {
            return FriendsFailure.AccountNotFound;
        }

        var displayName = await FindDisplayNameAsync(targetId, cancellationToken).ConfigureAwait(false);
        if (displayName is null || !await CanReportAsync(accountId, targetId, cancellationToken).ConfigureAwait(false))
        {
            return FriendsFailure.AccountNotFound;
        }

        if (await HasOpenReportAsync(accountId, targetId, cancellationToken).ConfigureAwait(false))
        {
            return FriendsFailure.None;
        }

        var report = new Report
        {
            Id = Guid.CreateVersion7(),
            ReporterId = accountId,
            ReportedId = targetId,
            ReportedDisplayName = displayName,
            Reason = reason,
            Comment = comment,
            CreatedAtUtc = UtcNow(),
            Status = ReportStatus.Open
        };

        db.Reports.Add(report);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Otro reporte abierto del mismo emisor sobre la misma cuenta se guardó a la vez: no se duplica.
            db.ChangeTracker.Clear();
            return FriendsFailure.None;
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            db.ChangeTracker.Clear();
            return await GetMissingAccountFailureAsync(accountId, cancellationToken).ConfigureAwait(false);
        }

        LogReported(report.Id, accountId, targetId, reason);
        return FriendsFailure.None;
    }

    /// <summary>
    /// Inserta el bloqueo (primero se escribe: en SQLite evita el bloqueo mutuo entre transacciones) y borra la
    /// amistad, las solicitudes de la pareja y las reacciones de cada uno sobre las publicaciones del otro, y saca de
    /// las salas compartidas a la cuenta bloqueada (<see cref="IRoomsService.ApplyBlockAsync"/>). Si no se
    /// borra ninguna amistad ni solicitud, la relación desapareció mientras tanto: no
    /// se confirma y devuelve <c>false</c>. Las violaciones de unicidad o de FK se propagan al llamador.
    /// </summary>
    private async Task<bool> InsertBlockInTransactionAsync(Block block, AccountPair pair, CancellationToken cancellationToken)
    {
        // Cada intento de la estrategia de ejecución empieza limpio.
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            db.Blocks.Add(block);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var deleted = await db.FriendRequests
                .Where(r => r.UserLowId == pair.LowId && r.UserHighId == pair.HighId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            deleted += await db.Friendships
                .Where(f => f.UserLowId == pair.LowId && f.UserHighId == pair.HighId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (deleted == 0)
            {
                // Sin Commit: el bloqueo se descarta.
                db.ChangeTracker.Clear();
                return false;
            }

            await SocialQueries.DeleteCrossReactionsAsync(db, block.BlockerId, block.BlockedId, cancellationToken)
                .ConfigureAwait(false);
            // Salas compartidas: sale quien es bloqueado (si organizaba, la sala termina).
            await rooms.ApplyBlockAsync(block.BlockerId, block.BlockedId, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private async Task<bool> CanReportAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken) =>
        await db.Blocks
            .AnyAsync(b => b.BlockerId == accountId && b.BlockedId == targetId, cancellationToken)
            .ConfigureAwait(false)
        || await SocialQueries.HasRelationAsync(db, new AccountPair(accountId, targetId), cancellationToken)
            .ConfigureAwait(false);

    private Task<bool> HasOpenReportAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken) =>
        db.Reports.AnyAsync(
            r => r.ReporterId == accountId && r.ReportedId == targetId && r.Status == ReportStatus.Open,
            cancellationToken);

    private Task<BlockedItem?> FindBlockAsync(Guid accountId, Guid targetId, CancellationToken cancellationToken) =>
        db.Blocks
            .AsNoTracking()
            .Where(b => b.BlockerId == accountId && b.BlockedId == targetId)
            .Select(b => new BlockedItem(b.BlockedId, b.Blocked!.DisplayName, b.CreatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    private Task<string?> FindDisplayNameAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<FriendsFailure> GetMissingAccountFailureAsync(Guid accountId, CancellationToken cancellationToken) =>
        await db.Users.AnyAsync(u => u.Id == accountId, cancellationToken).ConfigureAwait(false)
            ? FriendsFailure.AccountNotFound
            : FriendsFailure.UnknownAccount;

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information, Message = "La cuenta {AccountId} bloqueó a {BlockedId}.")]
    private partial void LogBlocked(Guid accountId, Guid blockedId);

    [LoggerMessage(Level = LogLevel.Information, Message = "La cuenta {AccountId} desbloqueó a {BlockedId}.")]
    private partial void LogUnblocked(Guid accountId, Guid blockedId);

    // El comentario no se registra: puede contener datos personales.
    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Reporte {ReportId} creado: {ReporterId} reportó a {ReportedId} (motivo {Reason}).")]
    private partial void LogReported(Guid reportId, Guid reporterId, Guid reportedId, string reason);
}
