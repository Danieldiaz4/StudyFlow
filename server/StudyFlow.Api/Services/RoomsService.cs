using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public enum RoomsFailure
{
    None,

    /// <summary>La cuenta autenticada ya no existe (401).</summary>
    UnknownAccount,

    /// <summary>Sala inexistente, en la que la cuenta no está o de la que fue expulsada (indistinguibles: 404).</summary>
    NotFound,

    /// <summary>Operación reservada al organizador (403).</summary>
    Forbidden,

    /// <summary>Código inexistente, caducado, regenerado o de una sala terminada (404).</summary>
    InvalidCode,

    /// <summary>La cuenta no es una amistad actual (sin bloqueo) del organizador (403).</summary>
    NotFriends,

    RoomLimit,

    RoomFull,

    /// <summary>La cuenta fue expulsada de esa sala.</summary>
    Removed,

    /// <summary>La cuenta bloqueó a alguien que está dentro.</summary>
    AccountBlocked,

    /// <summary>Alguien que está dentro bloqueó a la cuenta.</summary>
    BlockedByAccount,

    /// <summary>La operación no es válida en el estado actual de la sala.</summary>
    InvalidState,

    NotEnoughParticipants,

    /// <summary>El organizador intentó expulsarse a sí mismo (400).</summary>
    CannotRemoveSelf
}

public sealed record RoomsResult(RoomDto? Value, RoomsFailure Failure)
{
    public static RoomsResult Success(RoomDto value) => new(value, RoomsFailure.None);

    public static RoomsResult Fail(RoomsFailure failure) => new(null, failure);
}

public interface IRoomsService
{
    /// <summary>
    /// Crea la sala (en <c>lobby</c>) con el organizador dentro y su código, que solo viaja en esta respuesta y al
    /// regenerarlo. Antes borra las salas terminadas hace más de la retención. Fallos: <c>RoomLimit</c>,
    /// <c>UnknownAccount</c>.
    /// </summary>
    Task<RoomsResult> CreateRoomAsync(Guid accountId, RoomPlan plan, CancellationToken cancellationToken);

    /// <summary>Sala abierta en la que la cuenta está dentro, o <c>null</c>.</summary>
    Task<RoomDto?> GetCurrentAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Une a la cuenta con el código ya normalizado (idempotente si ya está dentro; permite volver tras salir).
    /// Fallos: <c>InvalidCode</c>, <c>Removed</c>, <c>AccountBlocked</c>, <c>BlockedByAccount</c>, <c>NotFriends</c>,
    /// <c>RoomLimit</c>, <c>RoomFull</c> y <c>UnknownAccount</c>.
    /// </summary>
    Task<RoomsResult> JoinAsync(Guid accountId, string normalizedCode, CancellationToken cancellationToken);

    /// <summary>La sala (consolidando su fin si toca) o <c>null</c> si no existe o la cuenta no está dentro.</summary>
    Task<RoomDto?> GetRoomAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Latido: actualiza la presencia de la cuenta y devuelve la sala (también terminada). Fallo: <c>NotFound</c>.</summary>
    Task<RoomsResult> HeartbeatAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador, desde <c>lobby</c> y con el mínimo de participantes dentro.</summary>
    Task<RoomsResult> StartAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador y en <c>running</c>; idempotente en <c>paused</c>.</summary>
    Task<RoomsResult> PauseAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador y en <c>paused</c>; idempotente en <c>running</c>.</summary>
    Task<RoomsResult> ResumeAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador; termina con <c>organizer_ended</c> (idempotente).</summary>
    Task<RoomsResult> EndAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Sale (idempotente). Si sale el organizador de una sala abierta, termina con <c>organizer_left</c>.</summary>
    Task<RoomsResult> LeaveAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador y sin terminar: nuevo código (invalida el anterior), devuelto en claro.</summary>
    Task<RoomsResult> RegenerateCodeAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken);

    /// <summary>Solo el organizador; expulsa a <paramref name="targetId"/> (idempotente; no a sí mismo).</summary>
    Task<RoomsResult> RemoveParticipantAsync(
        Guid accountId, Guid roomId, Guid targetId, CancellationToken cancellationToken);

    /// <summary>
    /// Regla de bloqueos: en las salas abiertas donde las dos cuentas están dentro, saca a
    /// <paramref name="blockedId"/>; si es el organizador, la sala termina (<c>organizer_left</c>). No abre
    /// transacción: el llamador la ejecuta dentro de la del bloqueo.
    /// </summary>
    Task ApplyBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken);

    /// <summary>
    /// Saca a la cuenta de sus salas (si organizaba una abierta, termina con <c>organizer_left</c>) y borra sus filas.
    /// No abre transacción: el llamador debe ejecutarlo dentro de la misma que el borrado de la cuenta.
    /// </summary>
    Task DeleteRoomDataAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>
/// Salas de estudio. La fase y los fines por plan cumplido o caducidad se derivan de <see cref="TimeProvider"/> y se
/// consolidan de forma perezosa e idempotente (cerrando el tramo abierto en el instante exacto del fin). Cada escritura
/// abre una transacción cuya primera sentencia escribe en la fila de la sala (crear y unirse reclaman antes la de la
/// cuenta): así las operaciones sobre una sala quedan serializadas y los límites y estados se comprueban dentro.
/// </summary>
public sealed partial class RoomsService(
    AppDbContext db,
    IOptions<RoomsOptions> options,
    TimeProvider timeProvider,
    ILogger<RoomsService> logger) : IRoomsService
{
    /// <summary>Intentos ante una violación de unicidad (código repetido o peticiones simultáneas).</summary>
    private const int MaxAttempts = 3;

    private RoomsOptions Limits => options.Value;

    private TimeSpan Retention => TimeSpan.FromDays(Limits.EndedRetentionDays);

    private TimeSpan PresenceTimeout => TimeSpan.FromSeconds(Limits.PresenceTimeoutSeconds);

    private RoomLifetimes Lifetimes => RoomLifetimes.From(Limits);

    /// <summary>Lo más que puede durar una sala desde su creación (<c>lobby</c> completo más el tope desde el inicio).</summary>
    private TimeSpan LatestLifetime => Lifetimes.Lobby + Lifetimes.Max;

    public async Task<RoomsResult> CreateRoomAsync(Guid accountId, RoomPlan plan, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await PurgeEndedRoomsAsync(now, cancellationToken).ConfigureAwait(false);
        await ConsolidateOpenRoomsOfAsync(accountId, now, cancellationToken).ConfigureAwait(false);

        var roomId = Guid.CreateVersion7(now);
        var strategy = db.Database.CreateExecutionStrategy();
        for (var attempt = 1; ; attempt++)
        {
            var code = InvitationCode.Generate();
            try
            {
                var failure = await strategy.ExecuteAsync(
                    ct => CreateInTransactionAsync(accountId, roomId, plan, InvitationCode.Hash(code), now, ct),
                    cancellationToken).ConfigureAwait(false);
                if (failure != RoomsFailure.None)
                {
                    return RoomsResult.Fail(failure);
                }

                LogRoomCreated(roomId, accountId, plan.Blocks, plan.StudyMinutes, plan.BreakMinutes);
                return await BuildResultAsync(accountId, roomId, now, code, RoomVisibility.Inside, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // El hash del código ya es de otra sala abierta: se genera otro.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                return RoomsResult.Fail(RoomsFailure.UnknownAccount);
            }
        }
    }

    public async Task<RoomDto?> GetCurrentAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await ConsolidateOpenRoomsOfAsync(accountId, now, cancellationToken).ConfigureAwait(false);

        var roomId = await OpenRoomsOf(accountId, now)
            .OrderByDescending(p => p.JoinedAtUtc)
            .Select(p => (Guid?)p.RoomId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return roomId is { } id
            ? await BuildAsync(accountId, id, now, code: null, RoomVisibility.Inside, cancellationToken).ConfigureAwait(false)
            : null;
    }

    public async Task<RoomsResult> JoinAsync(Guid accountId, string normalizedCode, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var hash = InvitationCode.Hash(normalizedCode);
        var roomId = await db.StudyRooms
            .AsNoTracking()
            .Where(r => r.CodeHash == hash && r.CodeExpiresAtUtc > now && r.EndedAtUtc == null)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (roomId is not { } id)
        {
            return RoomsResult.Fail(RoomsFailure.InvalidCode);
        }

        // Fuera de la transacción: consolidar las otras salas de la cuenta (para el límite) y esta.
        await ConsolidateOpenRoomsOfAsync(accountId, now, cancellationToken).ConfigureAwait(false);
        await ConsolidateIfDueAsync(id, now, cancellationToken).ConfigureAwait(false);

        var strategy = db.Database.CreateExecutionStrategy();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                RoomsFailure failure;
                (failure, now) = await strategy.ExecuteAsync(
                    async ct =>
                    {
                        db.ChangeTracker.Clear();
                        try
                        {
                            return await JoinInTransactionAsync(accountId, id, hash, ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            await RollbackPendingAsync().ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                if (failure != RoomsFailure.None)
                {
                    return RoomsResult.Fail(failure);
                }

                return await BuildResultAsync(accountId, id, now, code: null, RoomVisibility.Inside, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // La misma cuenta se unió a la vez desde otra petición: se reintenta y ya estará dentro.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                return RoomsResult.Fail(await AccountExistsAsync(accountId, cancellationToken).ConfigureAwait(false)
                    ? RoomsFailure.InvalidCode
                    : RoomsFailure.UnknownAccount);
            }
        }
    }

    public async Task<RoomDto?> GetRoomAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await ConsolidateIfDueAsync(roomId, now, cancellationToken).ConfigureAwait(false);
        return await BuildAsync(accountId, roomId, now, code: null, RoomVisibility.Inside, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RoomsResult> HeartbeatAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await ConsolidateIfDueAsync(roomId, now, cancellationToken).ConfigureAwait(false);

        // Una sola sentencia: el latido es frecuente y no necesita serializarse con el resto.
        await db.StudyRoomParticipants
            .Where(p => p.RoomId == roomId && p.AccountId == accountId && p.LeftAtUtc == null && !p.Removed)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenUtc, (DateTime?)now), cancellationToken)
            .ConfigureAwait(false);

        return await BuildResultAsync(accountId, roomId, now, code: null, RoomVisibility.Inside, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<RoomsResult> StartAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken) =>
        WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            if (snapshot.Status != RoomStatus.Lobby)
            {
                return RoomsFailure.InvalidState;
            }

            if (snapshot.InsideCount < Limits.MinParticipants)
            {
                return RoomsFailure.NotEnoughParticipants;
            }

            db.StudyRoomRuns.Add(new StudyRoomRun { RoomId = roomId, Index = 0, StartUtc = now });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await db.StudyRooms
                .Where(r => r.Id == roomId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.StartedAtUtc, (DateTime?)now), ct)
                .ConfigureAwait(false);
            LogRoomStarted(roomId, snapshot.InsideCount);
            return RoomsFailure.None;
        }, cancellationToken);

    public Task<RoomsResult> PauseAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken) =>
        WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            switch (snapshot.Status)
            {
                case RoomStatus.Paused:
                    return RoomsFailure.None;
                case RoomStatus.Running:
                    await CloseOpenRunAsync(roomId, now, ct).ConfigureAwait(false);
                    return RoomsFailure.None;
                default:
                    return RoomsFailure.InvalidState;
            }
        }, cancellationToken);

    public Task<RoomsResult> ResumeAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken) =>
        WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            switch (snapshot.Status)
            {
                case RoomStatus.Running:
                    return RoomsFailure.None;
                case RoomStatus.Paused:
                    // Defensa ante un reloj que retrocede: el tramo nuevo nunca empieza antes del fin del anterior.
                    var lastEnd = snapshot.Runs.Count > 0 ? snapshot.Runs[^1].EndUtc : null;
                    var startUtc = lastEnd is { } end && end > now ? end : now;
                    db.StudyRoomRuns.Add(new StudyRoomRun { RoomId = roomId, Index = snapshot.Runs.Count, StartUtc = startUtc });
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    return RoomsFailure.None;
                default:
                    return RoomsFailure.InvalidState;
            }
        }, cancellationToken);

    public Task<RoomsResult> EndAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken) =>
        WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            if (snapshot.Status != RoomStatus.Ended)
            {
                await EndCoreAsync(roomId, now, RoomEndReasons.OrganizerEnded, ct).ConfigureAwait(false);
            }

            return RoomsFailure.None;
        }, cancellationToken);

    public Task<RoomsResult> LeaveAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken) =>
        WriteAsync(accountId, roomId, RoomVisibility.Member, async (snapshot, now, ct) =>
        {
            if (!snapshot.Find(accountId)!.IsInside)
            {
                return RoomsFailure.None;
            }

            await db.StudyRoomParticipants
                .Where(p => p.RoomId == roomId && p.AccountId == accountId && p.LeftAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LeftAtUtc, (DateTime?)now), ct)
                .ConfigureAwait(false);

            if (snapshot.IsOrganizer(accountId) && snapshot.Status != RoomStatus.Ended)
            {
                await EndCoreAsync(roomId, now, RoomEndReasons.OrganizerLeft, ct).ConfigureAwait(false);
            }

            LogLeft(roomId, accountId);
            return RoomsFailure.None;
        }, cancellationToken);

    public async Task<RoomsResult> RegenerateCodeAsync(Guid accountId, Guid roomId, CancellationToken cancellationToken)
    {
        string? code = null;
        var result = await WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            if (snapshot.Status == RoomStatus.Ended)
            {
                return RoomsFailure.InvalidState;
            }

            // Nuevo en cada intento: una colisión del hash se resuelve con otro código.
            code = InvitationCode.Generate();
            var hash = InvitationCode.Hash(code);
            var expiresAt = RoomMath.CodeExpiresAt(
                now, snapshot.Room.CreatedAtUtc, TimeSpan.FromHours(Limits.CodeLifetimeHours), Lifetimes);
            await db.StudyRooms
                .Where(r => r.Id == roomId)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.CodeHash, hash)
                        .SetProperty(r => r.CodeExpiresAtUtc, expiresAt),
                    ct)
                .ConfigureAwait(false);
            return RoomsFailure.None;
        }, cancellationToken, codeOf: () => code).ConfigureAwait(false);

        if (result.Failure == RoomsFailure.None)
        {
            LogCodeRegenerated(roomId);
        }

        return result;
    }

    public Task<RoomsResult> RemoveParticipantAsync(
        Guid accountId, Guid roomId, Guid targetId, CancellationToken cancellationToken)
    {
        if (targetId == accountId)
        {
            return Task.FromResult(RoomsResult.Fail(RoomsFailure.CannotRemoveSelf));
        }

        return WriteAsync(accountId, roomId, RoomVisibility.Inside, async (snapshot, now, ct) =>
        {
            if (!snapshot.IsOrganizer(accountId))
            {
                return RoomsFailure.Forbidden;
            }

            var removed = await db.StudyRoomParticipants
                .Where(p => p.RoomId == roomId && p.AccountId == targetId && !p.Removed)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(p => p.Removed, true)
                        .SetProperty(p => p.LeftAtUtc, p => p.LeftAtUtc ?? (DateTime?)now),
                    ct)
                .ConfigureAwait(false);
            if (removed > 0)
            {
                LogRemoved(roomId, targetId);
            }

            return RoomsFailure.None;
        }, cancellationToken);
    }

    /// <summary>
    /// Se ejecuta dentro de la transacción del bloqueo. Orden de bloqueos (el mismo que al unirse: cuenta → sala):
    /// 1) las filas de las dos cuentas, por <c>Id</c> ascendente (dos bloqueos cruzados A→B y B→A no se esperan en
    /// ciclo); 2) la fila de cada sala compartida. Reclamar las cuentas antes de buscar las salas cierra la carrera
    /// con una unión en paralelo: una unión que ya tiene la cuenta termina antes y su fila se ve aquí; una posterior
    /// espera y, al entrar, ya ve el bloqueo confirmado y se rechaza.
    /// </summary>
    public async Task ApplyBlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        var (first, second) = blockerId.CompareTo(blockedId) <= 0 ? (blockerId, blockedId) : (blockedId, blockerId);
        await LockAccountAsync(first, cancellationToken).ConfigureAwait(false);
        await LockAccountAsync(second, cancellationToken).ConfigureAwait(false);

        var shared = await db.StudyRoomParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == blockedId && p.LeftAtUtc == null && !p.Removed
                && p.Room!.EndedAtUtc == null
                && db.StudyRoomParticipants.Any(q => q.RoomId == p.RoomId && q.AccountId == blockerId
                    && q.LeftAtUtc == null && !q.Removed))
            .Select(p => p.RoomId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var roomId in shared)
        {
            if (await LockRoomAsync(roomId, cancellationToken).ConfigureAwait(false) == 0)
            {
                continue;
            }

            // Hora tras reclamar la sala: no cierra un tramo antes de que empezara.
            var now = UtcNow();
            var organizerId = await ConsolidateCoreAsync(roomId, now, cancellationToken).ConfigureAwait(false);
            if (organizerId is not { } stillOpenOrganizer)
            {
                // Ya terminada (o borrada): nada que hacer.
                continue;
            }

            await db.StudyRoomParticipants
                .Where(p => p.RoomId == roomId && p.AccountId == blockedId && p.LeftAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LeftAtUtc, (DateTime?)now), cancellationToken)
                .ConfigureAwait(false);
            if (stillOpenOrganizer == blockedId)
            {
                await EndCoreAsync(roomId, now, RoomEndReasons.OrganizerLeft, cancellationToken).ConfigureAwait(false);
            }

            LogTakenOutByBlock(roomId, blockedId);
        }
    }

    public async Task DeleteRoomDataAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // 1. Se consolidan antes los fines ya debidos: un plan cumplido no pasa a «organizer_left». La hora se toma
        // tras reclamar cada sala para no cerrar un tramo antes de que empezara.
        var roomIds = await db.StudyRoomParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == accountId && p.Room!.EndedAtUtc == null)
            .Select(p => p.RoomId)
            .Union(db.StudyRooms.Where(r => r.OrganizerId == accountId && r.EndedAtUtc == null).Select(r => r.Id))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var roomId in roomIds)
        {
            if (await LockRoomAsync(roomId, cancellationToken).ConfigureAwait(false) > 0)
            {
                await ConsolidateCoreAsync(roomId, UtcNow(), cancellationToken).ConfigureAwait(false);
            }
        }

        // 2. Las salas abiertas que organizaba (ya reclamadas en el paso 1) terminan para todos.
        var now = UtcNow();
        var organized = await db.StudyRooms
            .AsNoTracking()
            .Where(r => r.OrganizerId == accountId && r.EndedAtUtc == null)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var roomId in organized)
        {
            await EndCoreAsync(roomId, now, RoomEndReasons.OrganizerLeft, cancellationToken).ConfigureAwait(false);
        }

        // 3. Sus filas se borran (FK sin cascada) y la FK del organizador queda nula.
        await db.StudyRoomParticipants
            .Where(p => p.AccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await db.StudyRooms
            .Where(r => r.OrganizerId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.OrganizerId, (Guid?)null), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Reclama la cuenta (serializa su límite), comprueba el límite de salas abiertas e inserta la sala.</summary>
    private async Task<RoomsFailure> CreateInTransactionAsync(
        Guid accountId, Guid roomId, RoomPlan plan, byte[] codeHash, DateTime now, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (await LockAccountAsync(accountId, cancellationToken).ConfigureAwait(false) == 0)
            {
                return RoomsFailure.UnknownAccount;
            }

            if (await OpenRoomsOf(accountId, now).CountAsync(cancellationToken).ConfigureAwait(false)
                >= Limits.MaxOpenRoomsPerAccount)
            {
                return RoomsFailure.RoomLimit;
            }

            var displayName = await GetDisplayNameAsync(accountId, cancellationToken).ConfigureAwait(false);
            if (displayName is null)
            {
                return RoomsFailure.UnknownAccount;
            }

            db.StudyRooms.Add(new StudyRoom
            {
                Id = roomId,
                OrganizerId = accountId,
                StudyMinutes = plan.StudyMinutes,
                BreakMinutes = plan.BreakMinutes,
                Blocks = plan.Blocks,
                CreatedAtUtc = now,
                CodeHash = codeHash,
                CodeExpiresAtUtc = RoomMath.CodeExpiresAt(
                    now, now, TimeSpan.FromHours(Limits.CodeLifetimeHours), Lifetimes)
            });
            db.StudyRoomParticipants.Add(new StudyRoomParticipant
            {
                RoomId = roomId,
                AccountId = accountId,
                DisplayNameSnapshot = displayName,
                JoinedAtUtc = now,
                LastSeenUtc = now
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return RoomsFailure.None;
        }
    }

    /// <summary>
    /// Mismo orden que al crear (cuenta → sala). La hora se toma tras reclamar las dos filas (como en
    /// <see cref="WriteInTransactionAsync"/>) y se devuelve para responder con la sala a esa hora.
    /// </summary>
    private async Task<(RoomsFailure Failure, DateTime Now)> JoinInTransactionAsync(
        Guid accountId, Guid roomId, byte[] codeHash, CancellationToken cancellationToken)
    {
        await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await LockAccountAsync(accountId, cancellationToken).ConfigureAwait(false) == 0)
        {
            return (RoomsFailure.UnknownAccount, UtcNow());
        }

        if (await LockRoomAsync(roomId, cancellationToken).ConfigureAwait(false) == 0)
        {
            return (RoomsFailure.InvalidCode, UtcNow());
        }

        var now = UtcNow();
        var failure = await JoinLockedAsync(accountId, roomId, codeHash, now, cancellationToken).ConfigureAwait(false);
        return (failure, now);
    }

    /// <summary>
    /// Con la cuenta y la sala ya reclamadas, comprueba: código vigente, expulsión, bloqueos con quien está dentro,
    /// amistad con el organizador, límite de salas de la cuenta y aforo; y une a la cuenta.
    /// </summary>
    private async Task<RoomsFailure> JoinLockedAsync(
        Guid accountId, Guid roomId, byte[] codeHash, DateTime now, CancellationToken cancellationToken)
    {
        await ConsolidateCoreAsync(roomId, now, cancellationToken).ConfigureAwait(false);
        var snapshot = await LoadSnapshotAsync(roomId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.Room.EndedAtUtc is not null || snapshot.Room.OrganizerId is not { } organizerId
            || snapshot.Room.CodeHash is not { } currentHash || !currentHash.AsSpan().SequenceEqual(codeHash)
            || snapshot.Room.CodeExpiresAtUtc <= now)
        {
            return RoomsFailure.InvalidCode;
        }

        var me = snapshot.Find(accountId);
        if (me is { Removed: true })
        {
            return RoomsFailure.Removed;
        }

        if (me is { IsInside: true })
        {
            // Ya dentro (reintento): sin cambios.
            await CommitAsync(cancellationToken).ConfigureAwait(false);
            return RoomsFailure.None;
        }

        var block = await GetBlockWithInsideAsync(accountId, snapshot, cancellationToken).ConfigureAwait(false);
        if (block != RoomsFailure.None)
        {
            return block;
        }

        if (!await SocialQueries.IsVisibleFriendAsync(db, organizerId, accountId, cancellationToken).ConfigureAwait(false))
        {
            return RoomsFailure.NotFriends;
        }

        if (await OpenRoomsOf(accountId, now).CountAsync(p => p.RoomId != roomId, cancellationToken).ConfigureAwait(false)
            >= Limits.MaxOpenRoomsPerAccount)
        {
            return RoomsFailure.RoomLimit;
        }

        if (snapshot.InsideCount >= Limits.MaxParticipants)
        {
            return RoomsFailure.RoomFull;
        }

        var displayName = await GetDisplayNameAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (displayName is null)
        {
            return RoomsFailure.UnknownAccount;
        }

        if (me is null)
        {
            db.StudyRoomParticipants.Add(new StudyRoomParticipant
            {
                RoomId = roomId,
                AccountId = accountId,
                DisplayNameSnapshot = displayName,
                JoinedAtUtc = now,
                LastSeenUtc = now
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }
        else
        {
            // Vuelve tras salir.
            await db.StudyRoomParticipants
                .Where(p => p.RoomId == roomId && p.AccountId == accountId && !p.Removed)
                .ExecuteUpdateAsync(s => s
                        .SetProperty(p => p.LeftAtUtc, (DateTime?)null)
                        .SetProperty(p => p.JoinedAtUtc, now)
                        .SetProperty(p => p.LastSeenUtc, (DateTime?)now)
                        .SetProperty(p => p.DisplayNameSnapshot, displayName),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        LogJoined(roomId, accountId);
        return RoomsFailure.None;
    }

    /// <summary>
    /// Bloqueo entre la cuenta y cualquiera que esté dentro. Si hay en los dos sentidos prevalece el propio
    /// (<see cref="RoomsFailure.AccountBlocked"/>), como en <see cref="SocialQueries.GetBlockDirectionAsync"/>.
    /// </summary>
    private async Task<RoomsFailure> GetBlockWithInsideAsync(
        Guid accountId, RoomSnapshot snapshot, CancellationToken cancellationToken)
    {
        var inside = snapshot.Participants.Where(p => p.IsInside).Select(p => p.AccountId).ToList();
        var blockers = await db.Blocks
            .AsNoTracking()
            .Where(b => (b.BlockerId == accountId && inside.Contains(b.BlockedId))
                || (b.BlockedId == accountId && inside.Contains(b.BlockerId)))
            .Select(b => b.BlockerId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (blockers.Contains(accountId))
        {
            return RoomsFailure.AccountBlocked;
        }

        return blockers.Count > 0 ? RoomsFailure.BlockedByAccount : RoomsFailure.None;
    }

    /// <summary>
    /// Escritura sobre una sala: en una transacción reclama la fila, consolida su fin si toca, carga la sala, comprueba
    /// que la cuenta puede verla y ejecuta la operación (se confirma solo si devuelve <see cref="RoomsFailure.None"/>).
    /// La hora se toma tras reclamar la fila (ver <see cref="WriteInTransactionAsync"/>) y se responde con la sala a esa
    /// misma hora.
    /// </summary>
    private async Task<RoomsResult> WriteAsync(
        Guid accountId,
        Guid roomId,
        RoomVisibility visibility,
        Func<RoomSnapshot, DateTime, CancellationToken, Task<RoomsFailure>> operation,
        CancellationToken cancellationToken,
        Func<string?>? codeOf = null)
    {
        var now = UtcNow();
        var strategy = db.Database.CreateExecutionStrategy();
        RoomsFailure failure;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                (failure, now) = await strategy.ExecuteAsync(
                    async ct =>
                    {
                        db.ChangeTracker.Clear();
                        try
                        {
                            return await WriteInTransactionAsync(accountId, roomId, visibility, operation, ct)
                                .ConfigureAwait(false);
                        }
                        finally
                        {
                            await RollbackPendingAsync().ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // Código repetido al regenerar o tramo abierto creado a la vez: se reintenta.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                failure = await AccountExistsAsync(accountId, cancellationToken).ConfigureAwait(false)
                    ? RoomsFailure.NotFound
                    : RoomsFailure.UnknownAccount;
                break;
            }
        }

        return failure == RoomsFailure.None
            ? await BuildResultAsync(accountId, roomId, now, codeOf?.Invoke(), visibility, cancellationToken)
                .ConfigureAwait(false)
            : RoomsResult.Fail(failure);
    }

    /// <summary>
    /// La hora se toma después de reclamar la fila de la sala: si dos órdenes esperan el bloqueo, la que entra después
    /// nunca decide con una hora anterior a la de la que la precedió (sus tramos no se solapan).
    /// </summary>
    private async Task<(RoomsFailure Failure, DateTime Now)> WriteInTransactionAsync(
        Guid accountId,
        Guid roomId,
        RoomVisibility visibility,
        Func<RoomSnapshot, DateTime, CancellationToken, Task<RoomsFailure>> operation,
        CancellationToken cancellationToken)
    {
        await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (await LockRoomAsync(roomId, cancellationToken).ConfigureAwait(false) == 0)
        {
            return (RoomsFailure.NotFound, UtcNow());
        }

        var now = UtcNow();
        await ConsolidateCoreAsync(roomId, now, cancellationToken).ConfigureAwait(false);
        var snapshot = await LoadSnapshotAsync(roomId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null || !RoomProjection.IsVisible(snapshot, accountId, visibility, now, Retention))
        {
            return (RoomsFailure.NotFound, now);
        }

        var failure = await operation(snapshot, now, cancellationToken).ConfigureAwait(false);
        if (failure == RoomsFailure.None)
        {
            await CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return (failure, now);
    }

    /// <summary>Consolida el fin derivado si ya ha llegado (en su propia transacción). Barato si no toca.</summary>
    private async Task ConsolidateIfDueAsync(Guid roomId, DateTime now, CancellationToken cancellationToken)
    {
        var snapshot = await LoadSnapshotAsync(roomId, cancellationToken, withParticipants: false).ConfigureAwait(false);
        if (snapshot is null || snapshot.Room.EndedAtUtc is not null || GetDerivedEnd(snapshot, now) is null)
        {
            return;
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    if (await LockRoomAsync(roomId, ct).ConfigureAwait(false) > 0)
                    {
                        await ConsolidateCoreAsync(roomId, now, ct).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Consolida las salas abiertas en las que la cuenta está dentro (normalmente una).</summary>
    private async Task ConsolidateOpenRoomsOfAsync(Guid accountId, DateTime now, CancellationToken cancellationToken)
    {
        var roomIds = await db.StudyRoomParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == accountId && p.LeftAtUtc == null && !p.Removed && p.Room!.EndedAtUtc == null)
            .Select(p => p.RoomId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var roomId in roomIds)
        {
            await ConsolidateIfDueAsync(roomId, now, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sin abrir transacción (el llamador ya reclamó la fila de la sala): si el fin derivado ha llegado, cierra el
    /// tramo abierto y fija el fin en el instante exacto. Idempotente. Devuelve el organizador si la sala sigue
    /// abierta, o <c>null</c> si terminó, no existe o no tiene organizador.
    /// </summary>
    private async Task<Guid?> ConsolidateCoreAsync(Guid roomId, DateTime now, CancellationToken cancellationToken)
    {
        var snapshot = await LoadSnapshotAsync(roomId, cancellationToken, withParticipants: false).ConfigureAwait(false);
        if (snapshot is null || snapshot.Room.EndedAtUtc is not null)
        {
            return null;
        }

        if (GetDerivedEnd(snapshot, now) is { } end)
        {
            await EndCoreAsync(roomId, end.EndedAtUtc, end.Reason, cancellationToken).ConfigureAwait(false);
            LogRoomEnded(roomId, end.Reason);
            return null;
        }

        return snapshot.Room.OrganizerId;
    }

    /// <summary>Cierra el tramo abierto y termina la sala (si no lo estaba) liberando su código.</summary>
    private async Task EndCoreAsync(Guid roomId, DateTime endedAt, string reason, CancellationToken cancellationToken)
    {
        await CloseOpenRunAsync(roomId, endedAt, cancellationToken).ConfigureAwait(false);
        var ended = await db.StudyRooms
            .Where(r => r.Id == roomId && r.EndedAtUtc == null)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.EndedAtUtc, (DateTime?)endedAt)
                    .SetProperty(r => r.EndReason, reason)
                    .SetProperty(r => r.CodeHash, (byte[]?)null),
                cancellationToken)
            .ConfigureAwait(false);
        if (ended > 0 && reason is RoomEndReasons.OrganizerEnded or RoomEndReasons.OrganizerLeft)
        {
            LogRoomEnded(roomId, reason);
        }
    }

    /// <summary>Cierra el tramo abierto; nunca antes de su inicio (defensa ante un reloj que retrocede).</summary>
    private Task<int> CloseOpenRunAsync(Guid roomId, DateTime endUtc, CancellationToken cancellationToken) =>
        db.StudyRoomRuns
            .Where(r => r.RoomId == roomId && r.EndUtc == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.EndUtc, r => (DateTime?)(r.StartUtc > endUtc ? r.StartUtc : endUtc)),
                cancellationToken);

    private RoomEnd? GetDerivedEnd(RoomSnapshot snapshot, DateTime now) =>
        RoomMath.GetDerivedEnd(
            snapshot.Plan, snapshot.Room.CreatedAtUtc, snapshot.Runs, Lifetimes, now);

    /// <summary>
    /// Borrado perezoso: salas terminadas hace más de la retención y salas sin consolidar creadas hace más que su vida
    /// más larga posible (<c>lobby</c> + tope desde el inicio, 30 h) más la retención (terminaron seguro antes).
    /// Tramos y participantes se borran en cascada.
    /// </summary>
    private async Task PurgeEndedRoomsAsync(DateTime now, CancellationToken cancellationToken)
    {
        var endedCutoff = now - Retention;
        var staleCutoff = now - LatestLifetime - Retention;
        var purged = await db.StudyRooms
            .Where(r => (r.EndedAtUtc != null && r.EndedAtUtc < endedCutoff)
                || (r.EndedAtUtc == null && r.CreatedAtUtc < staleCutoff))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        if (purged > 0)
        {
            LogPurged(purged);
        }
    }

    /// <summary>
    /// Filas de la cuenta dentro de salas sin terminar. Las que pasaron su tope (sin iniciar: <c>lobby</c> desde la
    /// creación; iniciadas: tope desde el inicio) terminaron seguro aunque no se hayan consolidado.
    /// </summary>
    private IQueryable<StudyRoomParticipant> OpenRoomsOf(Guid accountId, DateTime now)
    {
        var lobbyCutoff = now - Lifetimes.Lobby;
        var startedCutoff = now - Lifetimes.Max;
        return db.StudyRoomParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == accountId && p.LeftAtUtc == null && !p.Removed
                && p.Room!.EndedAtUtc == null
                && (p.Room.StartedAtUtc == null
                    ? p.Room.CreatedAtUtc > lobbyCutoff
                    : p.Room.StartedAtUtc > startedCutoff));
    }

    /// <summary>Escribe en la fila de la sala sin cambiarla: serializa sus operaciones. 0 si no existe.</summary>
    private Task<int> LockRoomAsync(Guid roomId, CancellationToken cancellationToken) =>
        db.StudyRooms
            .Where(r => r.Id == roomId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CodeExpiresAtUtc, r => r.CodeExpiresAtUtc), cancellationToken);

    /// <summary>Escribe en la fila de la cuenta sin cambiarla: serializa su límite de salas. 0 si no existe.</summary>
    private Task<int> LockAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .Where(u => u.Id == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ConcurrencyStamp, u => u.ConcurrencyStamp), cancellationToken);

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Revierte y libera la transacción abierta, si la hay (fallo de una comprobación o excepción).</summary>
    private async Task RollbackPendingAsync()
    {
        if (db.Database.CurrentTransaction is { } transaction)
        {
            // Sin token: la reversión debe completarse aunque la petición se haya cancelado.
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    private Task<bool> AccountExistsAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.Id == accountId, cancellationToken);

    private Task<string?> GetDisplayNameAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<RoomsResult> BuildResultAsync(
        Guid accountId, Guid roomId, DateTime now, string? code, RoomVisibility visibility,
        CancellationToken cancellationToken)
    {
        var dto = await BuildAsync(accountId, roomId, now, code, visibility, cancellationToken).ConfigureAwait(false);
        return dto is null ? RoomsResult.Fail(RoomsFailure.NotFound) : RoomsResult.Success(dto);
    }

    private async Task<RoomDto?> BuildAsync(
        Guid accountId, Guid roomId, DateTime now, string? code, RoomVisibility visibility,
        CancellationToken cancellationToken)
    {
        var snapshot = await LoadSnapshotAsync(roomId, cancellationToken).ConfigureAwait(false);
        return snapshot is not null && RoomProjection.IsVisible(snapshot, accountId, visibility, now, Retention)
            ? RoomProjection.Build(snapshot, accountId, now, code, PresenceTimeout)
            : null;
    }

    /// <summary>Sala, tramos y (si se piden) participantes con su nombre actual. Tres consultas.</summary>
    private async Task<RoomSnapshot?> LoadSnapshotAsync(
        Guid roomId, CancellationToken cancellationToken, bool withParticipants = true)
    {
        var room = await db.StudyRooms
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == roomId, cancellationToken)
            .ConfigureAwait(false);
        if (room is null)
        {
            return null;
        }

        var runs = await db.StudyRoomRuns
            .AsNoTracking()
            .Where(r => r.RoomId == roomId)
            .OrderBy(r => r.Index)
            .Select(r => new RoomRunSpan(r.StartUtc, r.EndUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var participants = withParticipants
            ? await db.StudyRoomParticipants
                .AsNoTracking()
                .Where(p => p.RoomId == roomId)
                .Select(p => new RoomParticipantView(
                    p.AccountId,
                    p.Account!.DisplayName,
                    p.JoinedAtUtc,
                    p.LeftAtUtc,
                    p.Removed,
                    p.LastSeenUtc))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false)
            : [];

        return new RoomSnapshot(room, runs, participants);
    }

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Sala {RoomId} creada por {AccountId}: {Blocks} bloques de {StudyMinutes} min (descanso {BreakMinutes} min).")]
    private partial void LogRoomCreated(Guid roomId, Guid accountId, int blocks, int studyMinutes, int breakMinutes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId}: {AccountId} se unió.")]
    private partial void LogJoined(Guid roomId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId} iniciada con {Count} participantes.")]
    private partial void LogRoomStarted(Guid roomId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId}: {AccountId} salió.")]
    private partial void LogLeft(Guid roomId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId}: {AccountId} expulsada por el organizador.")]
    private partial void LogRemoved(Guid roomId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId}: {AccountId} sale por un bloqueo.")]
    private partial void LogTakenOutByBlock(Guid roomId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId}: código regenerado.")]
    private partial void LogCodeRegenerated(Guid roomId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sala {RoomId} terminada ({Reason}).")]
    private partial void LogRoomEnded(Guid roomId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} salas terminadas borradas.")]
    private partial void LogPurged(int count);
}
