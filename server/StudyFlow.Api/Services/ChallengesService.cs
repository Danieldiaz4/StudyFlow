using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public enum ChallengesFailure
{
    None,

    /// <summary>La cuenta autenticada ya no existe (401).</summary>
    UnknownAccount,

    /// <summary>Reto inexistente o en el que la cuenta no participa ni está invitada (indistinguibles: 404).</summary>
    NotFound,

    /// <summary>Operación reservada al organizador o a un participante activo (403).</summary>
    Forbidden,

    /// <summary>Algún invitado no es una amistad actual sin bloqueo (o no existe).</summary>
    NotFriends,

    ChallengeLimit,

    ParticipantLimit,

    /// <summary>Operación solo válida antes del inicio y el reto ya está en curso.</summary>
    ChallengeStarted,

    /// <summary>El reto ya terminó, está en la ventana de envío o se canceló.</summary>
    ChallengeEnded,

    ChallengeNotStarted,

    SubmissionClosed,

    /// <summary>La cuenta bloqueó al organizador.</summary>
    AccountBlocked,

    /// <summary>El organizador bloqueó a la cuenta.</summary>
    BlockedByAccount
}

public sealed record ChallengesResult<T>(T? Value, ChallengesFailure Failure)
    where T : class
{
    public static ChallengesResult<T> Success(T value) => new(value, ChallengesFailure.None);

    public static ChallengesResult<T> Fail(ChallengesFailure failure) => new(null, failure);
}

/// <summary>Reto ya validado (<c>ChallengeValidator.ValidateCreate</c>) listo para guardar.</summary>
public sealed record NewChallenge(
    string Title,
    DateOnly StartDate,
    string TimeZoneId,
    TimeZoneInfo TimeZone,
    int GoalMinutes,
    IReadOnlyList<Guid> InviteeIds);

/// <summary>Sesión enviada ya validada (<c>ChallengeValidator.ValidateContributions</c>).</summary>
public sealed record ChallengeSession(Guid SessionId, DateTime StartedAtUtc, int DurationSeconds);

public interface IChallengesService
{
    /// <summary>
    /// Crea el reto con el organizador activo y las invitaciones. Fallos: <see cref="ChallengesFailure.ParticipantLimit"/>,
    /// <see cref="ChallengesFailure.NotFriends"/>, <see cref="ChallengesFailure.ChallengeLimit"/> y
    /// <see cref="ChallengesFailure.UnknownAccount"/>.
    /// </summary>
    Task<ChallengesResult<ChallengeDto>> CreateChallengeAsync(
        Guid accountId, NewChallenge challenge, CancellationToken cancellationToken);

    /// <summary>
    /// Invitaciones vigentes, retos no terminados y los terminados más recientes (incluidos cancelados). Consolida
    /// antes los que lo necesiten.
    /// </summary>
    Task<ChallengesResponse> GetChallengesAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>El reto (consolidándolo si toca) o <c>null</c> si no existe o no es visible para la cuenta.</summary>
    Task<ChallengeDto?> GetChallengeAsync(Guid accountId, Guid challengeId, CancellationToken cancellationToken);

    /// <summary>
    /// Invita (o reinvita a quien rechazó, fue retirado o salió antes del inicio). Solo el organizador y antes del inicio.
    /// Los ya invitados o activos se ignoran. Fallos: <c>NotFound</c>, <c>Forbidden</c>, <c>ChallengeStarted</c>,
    /// <c>ChallengeEnded</c>, <c>ParticipantLimit</c> y <c>NotFriends</c>.
    /// </summary>
    Task<ChallengesResult<ChallengeDto>> InviteAsync(
        Guid accountId, Guid challengeId, IReadOnlyList<Guid> inviteeIds, CancellationToken cancellationToken);

    /// <summary>Retira una invitación pendiente (idempotente). Solo el organizador y antes del inicio.</summary>
    Task<ChallengesResult<ChallengeDto>> RevokeInvitationAsync(
        Guid accountId, Guid challengeId, Guid inviteeId, CancellationToken cancellationToken);

    /// <summary>
    /// Acepta la invitación con la meta (idempotente si ya es activo). Fallos: <c>NotFound</c>, <c>ChallengeStarted</c>,
    /// <c>AccountBlocked</c>, <c>BlockedByAccount</c>, <c>ChallengeLimit</c> y <c>UnknownAccount</c>.
    /// </summary>
    Task<ChallengesResult<ChallengeDto>> AcceptAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken);

    /// <summary>
    /// Rechaza la invitación (idempotente). Devuelve <c>None</c>, <c>NotFound</c> (sin fila, retirada, caducada o de un
    /// reto cancelado) o <c>Forbidden</c> (ya participa). Quien ya rechazó o salió antes del inicio recibe <c>None</c>.
    /// </summary>
    Task<ChallengesFailure> DeclineAsync(Guid accountId, Guid challengeId, CancellationToken cancellationToken);

    /// <summary>Cambia la meta propia antes del inicio. Fallos: <c>NotFound</c>, <c>Forbidden</c>, <c>ChallengeStarted</c>, <c>ChallengeEnded</c>.</summary>
    Task<ChallengesResult<ChallengeDto>> UpdateGoalAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken);

    /// <summary>
    /// Abandona (idempotente). El organizador antes del inicio cancela el reto (<c>organizer_left</c>); si tras el
    /// inicio no queda nadie activo, se cancela (<c>no_active_participants</c>). Tras el fin: <c>ChallengeEnded</c>.
    /// </summary>
    Task<ChallengesResult<ChallengeDto>> LeaveAsync(Guid accountId, Guid challengeId, CancellationToken cancellationToken);

    /// <summary>
    /// Sustituye las sesiones del dispositivo y devuelve los segundos contados del participante. Las sesiones ya
    /// enviadas desde otro dispositivo y las que no tocan el periodo se ignoran. Fallos: <c>NotFound</c>,
    /// <c>ChallengeNotStarted</c> y <c>SubmissionClosed</c>.
    /// </summary>
    Task<ChallengesResult<ChallengeContributionsResponse>> SubmitContributionsAsync(
        Guid accountId,
        Guid challengeId,
        Guid deviceId,
        IReadOnlyList<ChallengeSession> sessions,
        CancellationToken cancellationToken);

    /// <summary>
    /// Borra las contribuciones de la cuenta y sus filas en retos no consolidados (cuenta como baja; si organizaba uno
    /// pendiente, se cancela) y anonimiza sus filas en los consolidados. No abre transacción: el llamador debe
    /// ejecutarlo dentro de la misma que el borrado de la cuenta.
    /// </summary>
    Task DeleteChallengeDataAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>
/// Retos cooperativos. El estado se deriva de <see cref="TimeProvider"/>; la comprobación del inicio y la consolidación
/// se guardan de forma perezosa e idempotente (la primera petición que las detecta, reclamando la fila del reto con un
/// UPDATE condicional). Cada escritura abre una transacción cuya primera sentencia escribe en la fila del reto: así
/// las operaciones sobre un mismo reto quedan serializadas (y en SQLite se evita el bloqueo mutuo) y los límites y
/// estados se comprueban dentro de ella. Los duplicados los impiden los índices únicos.
/// </summary>
public sealed partial class ChallengesService(
    AppDbContext db,
    IOptions<ChallengesOptions> options,
    TimeProvider timeProvider,
    ILogger<ChallengesService> logger) : IChallengesService
{
    /// <summary>Intentos ante una violación de unicidad por peticiones simultáneas.</summary>
    private const int MaxAttempts = 3;

    public async Task<ChallengesResult<ChallengeDto>> CreateChallengeAsync(
        Guid accountId, NewChallenge challenge, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        if (1 + challenge.InviteeIds.Count > limits.MaxParticipants)
        {
            return ChallengesResult<ChallengeDto>.Fail(ChallengesFailure.ParticipantLimit);
        }

        var now = UtcNow();
        var period = ChallengeMath.ComputePeriod(
            challenge.StartDate, challenge.TimeZone, TimeSpan.FromHours(limits.SubmissionWindowHours));
        var challengeId = Guid.CreateVersion7(now);

        var strategy = db.Database.CreateExecutionStrategy();
        ChallengesFailure failure;
        try
        {
            failure = await strategy.ExecuteAsync(
                ct => CreateInTransactionAsync(accountId, challengeId, challenge, period, now, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // Un invitado (o la propia cuenta) se borró mientras tanto.
            db.ChangeTracker.Clear();
            failure = await AccountExistsAsync(accountId, cancellationToken).ConfigureAwait(false)
                ? ChallengesFailure.NotFriends
                : ChallengesFailure.UnknownAccount;
        }

        if (failure != ChallengesFailure.None)
        {
            return ChallengesResult<ChallengeDto>.Fail(failure);
        }

        LogChallengeCreated(challengeId, accountId, challenge.InviteeIds.Count);
        return await BuildResultAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChallengesResponse> GetChallengesAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var mine = db.ChallengeParticipants.AsNoTracking().Where(p => p.AccountId == accountId);
        // Una baja antes del inicio cuenta como rechazo, salvo la del organizador (canceló el reto y lo sigue viendo).
        var participating = mine.Where(p => p.State == ChallengeParticipantState.Active
            || (p.State == ChallengeParticipantState.Left
                && (p.IsOrganizer || p.LeftAtUtc >= p.Challenge!.StartUtc)));

        // Primero se guardan la comprobación del inicio y la consolidación pendientes (pocas: como mucho los retos no
        // terminados de la cuenta).
        var due = await participating
            .Where(p => p.Challenge!.CancelledAtUtc == null && p.Challenge.ConsolidatedAtUtc == null
                && ((p.Challenge.StartUtc <= now && !p.Challenge.StartSettled) || p.Challenge.SubmissionClosesUtc <= now))
            .Select(p => p.ChallengeId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in due)
        {
            await SettleIfDueAsync(id, now, cancellationToken).ConfigureAwait(false);
        }

        var invitations = await mine
            .Where(p => p.State == ChallengeParticipantState.Invited
                && p.Challenge!.CancelledAtUtc == null && p.Challenge.StartUtc > now)
            .OrderByDescending(p => p.InvitedAtUtc)
            .Select(p => p.ChallengeId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var open = await participating
            .Where(p => p.Challenge!.CancelledAtUtc == null && p.Challenge.ConsolidatedAtUtc == null)
            .OrderBy(p => p.Challenge!.StartUtc)
            .Select(p => p.ChallengeId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var finished = await participating
            .Where(p => p.Challenge!.CancelledAtUtc != null || p.Challenge.ConsolidatedAtUtc != null)
            .OrderByDescending(p => p.Challenge!.ConsolidatedAtUtc ?? p.Challenge.CancelledAtUtc)
            .ThenByDescending(p => p.ChallengeId)
            .Take(options.Value.RecentFinished)
            .Select(p => p.ChallengeId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var ordered = invitations.Concat(open).Concat(finished).Distinct().ToList();
        var snapshots = await LoadSnapshotsAsync(ordered, now, withSeconds: true, cancellationToken).ConfigureAwait(false);

        var items = ordered
            .Where(snapshots.ContainsKey)
            .Select(id => ChallengeProjection.Build(snapshots[id], accountId, now))
            .OfType<ChallengeDto>()
            .Select(ChallengeProjection.ToSummary)
            .ToList();
        return new ChallengesResponse(items);
    }

    public async Task<ChallengeDto?> GetChallengeAsync(Guid accountId, Guid challengeId, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await SettleIfDueAsync(challengeId, now, cancellationToken).ConfigureAwait(false);
        return await BuildAsync(accountId, challengeId, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChallengesResult<ChallengeDto>> InviteAsync(
        Guid accountId, Guid challengeId, IReadOnlyList<Guid> inviteeIds, CancellationToken cancellationToken)
    {
        if (1 + inviteeIds.Count > options.Value.MaxParticipants)
        {
            return ChallengesResult<ChallengeDto>.Fail(ChallengesFailure.ParticipantLimit);
        }

        return await WriteAsync(
            accountId,
            challengeId,
            ct => InviteInTransactionAsync(accountId, challengeId, inviteeIds, ct),
            onForeignKey: ChallengesFailure.NotFriends,
            cancellationToken).ConfigureAwait(false);
    }

    public Task<ChallengesResult<ChallengeDto>> RevokeInvitationAsync(
        Guid accountId, Guid challengeId, Guid inviteeId, CancellationToken cancellationToken) =>
        WriteAsync(
            accountId,
            challengeId,
            ct => RevokeInTransactionAsync(accountId, challengeId, inviteeId, ct),
            onForeignKey: ChallengesFailure.NotFound,
            cancellationToken);

    public Task<ChallengesResult<ChallengeDto>> AcceptAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken) =>
        WriteAsync(
            accountId,
            challengeId,
            ct => AcceptInTransactionAsync(accountId, challengeId, goalMinutes, ct),
            onForeignKey: ChallengesFailure.NotFound,
            cancellationToken);

    public async Task<ChallengesFailure> DeclineAsync(Guid accountId, Guid challengeId, CancellationToken cancellationToken)
    {
        // Una invitación caducada (tras el inicio) o de un reto cancelado no se toca: cae abajo como Invited y responde
        // NotFound, como aceptarla o leerla (deja de ser visible).
        // La hora se toma sin bloquear el reto (a diferencia de LockAndLoadAsync) y es inocuo: el UPDATE es atómico y
        // compara StartUtc en la propia sentencia; si una espera cruza el inicio, como mucho se rechaza una invitación
        // que caducaba en ese instante, que es equivalente a dejarla caducar (en ambos casos no participa).
        var now = UtcNow();
        var declined = await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId == accountId
                && p.State == ChallengeParticipantState.Invited
                && p.Challenge!.StartUtc > now && p.Challenge.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.State, ChallengeParticipantState.Declined), cancellationToken)
            .ConfigureAwait(false);
        if (declined > 0)
        {
            return ChallengesFailure.None;
        }

        var row = await db.ChallengeParticipants
            .AsNoTracking()
            .Where(p => p.ChallengeId == challengeId && p.AccountId == accountId)
            .Select(p => new { p.State, p.IsOrganizer, p.LeftAtUtc, p.Challenge!.StartUtc })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return ChallengesFailure.NotFound;
        }

        // Una baja antes del inicio cuenta como rechazo: rechazar de nuevo es inocuo.
        if (row.State == ChallengeParticipantState.Declined
            || ChallengeMath.LeftBeforeStart(row.State, row.IsOrganizer, row.LeftAtUtc, row.StartUtc))
        {
            return ChallengesFailure.None;
        }

        return row.State is ChallengeParticipantState.Active or ChallengeParticipantState.Left
            ? ChallengesFailure.Forbidden
            : ChallengesFailure.NotFound;
    }

    public Task<ChallengesResult<ChallengeDto>> UpdateGoalAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken) =>
        WriteAsync(
            accountId,
            challengeId,
            ct => UpdateGoalInTransactionAsync(accountId, challengeId, goalMinutes, ct),
            onForeignKey: ChallengesFailure.NotFound,
            cancellationToken);

    public async Task<ChallengesResult<ChallengeDto>> LeaveAsync(
        Guid accountId, Guid challengeId, CancellationToken cancellationToken)
    {
        // Quien no organiza y sale antes del inicio deja de ver el reto: su respuesta se construye dentro de la
        // transacción (sin el filtro de visibilidad y sin datos del grupo). Se reinicia en cada intento.
        ChallengeDto? leaverView = null;
        var failure = await WriteCoreAsync(
            accountId,
            challengeId,
            async ct =>
            {
                var (result, view) = await LeaveInTransactionAsync(accountId, challengeId, ct).ConfigureAwait(false);
                leaverView = view;
                return result;
            },
            onForeignKey: ChallengesFailure.NotFound,
            cancellationToken).ConfigureAwait(false);

        if (failure != ChallengesFailure.None)
        {
            return ChallengesResult<ChallengeDto>.Fail(failure);
        }

        return leaverView is not null
            ? ChallengesResult<ChallengeDto>.Success(leaverView)
            : await BuildResultAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChallengesResult<ChallengeContributionsResponse>> SubmitContributionsAsync(
        Guid accountId,
        Guid challengeId,
        Guid deviceId,
        IReadOnlyList<ChallengeSession> sessions,
        CancellationToken cancellationToken)
    {
        var now = UtcNow();
        await SettleIfDueAsync(challengeId, now, cancellationToken).ConfigureAwait(false);

        var strategy = db.Database.CreateExecutionStrategy();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var outcome = await strategy.ExecuteAsync(
                    async ct =>
                    {
                        db.ChangeTracker.Clear();
                        try
                        {
                            return await SubmitInTransactionAsync(accountId, challengeId, deviceId, sessions, ct)
                                .ConfigureAwait(false);
                        }
                        finally
                        {
                            await RollbackPendingAsync().ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                return outcome.Failure == ChallengesFailure.None
                    ? ChallengesResult<ChallengeContributionsResponse>.Success(
                        new ChallengeContributionsResponse(outcome.Seconds))
                    : ChallengesResult<ChallengeContributionsResponse>.Fail(outcome.Failure);
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // Otro dispositivo de la cuenta envió a la vez la misma sesión: se reintenta y ya se verá como existente.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                return ChallengesResult<ChallengeContributionsResponse>.Fail(
                    await AccountExistsAsync(accountId, cancellationToken).ConfigureAwait(false)
                        ? ChallengesFailure.NotFound
                        : ChallengesFailure.UnknownAccount);
            }
        }
    }

    public async Task DeleteChallengeDataAsync(Guid accountId, CancellationToken cancellationToken)
    {
        // 0. Se reclaman (UPDATE sin cambios, como LockAndLoadAsync) las filas de los retos abiertos en que participa,
        //    en orden de Id: así una baja, aceptación o envío simultáneo de otra persona en el mismo reto espera a este
        //    borrado (o este a ella) y la comprobación de «sin activos» del paso 5 ve el estado definitivo. El orden
        //    cuenta → reto es el mismo que al crear o aceptar (el llamador ya escribió la fila de la cuenta), pero
        //    InviteInTransactionAsync y SettleCoreAsync leen AspNetUsers con un reto ya bloqueado: sin
        //    READ_COMMITTED_SNAPSHOT esa lectura esperaría a esta cuenta y podría cerrar un ciclo. Por eso la base
        //    debe tener READ_COMMITTED_SNAPSHOT activo (requisito del contrato de la etapa 4).
        var unsettled = await db.ChallengeParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == accountId
                && p.Challenge!.CancelledAtUtc == null && p.Challenge.ConsolidatedAtUtc == null)
            .Select(p => p.ChallengeId)
            .OrderBy(id => id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in unsettled)
        {
            await db.Challenges
                .Where(c => c.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.StartSettled, c => c.StartSettled), cancellationToken)
                .ConfigureAwait(false);
        }

        // Hora tomada con los retos ya reclamados (ver LockAndLoadAsync).
        var now = UtcNow();

        // 1. Se guardan antes el inicio y la consolidación pendientes: así la baja no altera un resultado ya debido.
        foreach (var id in unsettled)
        {
            await SettleCoreAsync(id, now, cancellationToken).ConfigureAwait(false);
        }

        // 2. Contribuciones en cualquier reto (los consolidados ya guardaron sus segundos finales).
        await db.ChallengeContributions
            .Where(c => c.UserId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        // 3. Retos consolidados: se conserva la fila, anónima, con la instantánea del nombre.
        var displayName = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == accountId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? string.Empty;
        await db.ChallengeParticipants
            .Where(p => p.AccountId == accountId
                && db.Challenges.Any(c => c.Id == p.ChallengeId && c.ConsolidatedAtUtc != null))
            .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.DisplayNameSnapshot, displayName)
                    .SetProperty(p => p.AccountId, (Guid?)null),
                cancellationToken)
            .ConfigureAwait(false);

        // 4. Organizador de un reto pendiente: se cancela para todos.
        await db.Challenges
            .Where(c => c.OrganizerId == accountId && c.CancelledAtUtc == null && c.ConsolidatedAtUtc == null
                && c.StartUtc > now)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.CancelledAtUtc, (DateTime?)now)
                    .SetProperty(c => c.CancelReason, ChallengeCancelReasons.OrganizerLeft),
                cancellationToken)
            .ConfigureAwait(false);

        // 5. Retos empezados en los que estaba activa: tras la baja puede no quedar nadie.
        var startedActive = await db.ChallengeParticipants
            .AsNoTracking()
            .Where(p => p.AccountId == accountId && p.State == ChallengeParticipantState.Active
                && p.Challenge!.CancelledAtUtc == null && p.Challenge.ConsolidatedAtUtc == null
                && p.Challenge.StartUtc <= now)
            .Select(p => p.ChallengeId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // 6. Filas en retos no consolidados: se borran (cuenta como baja).
        await db.ChallengeParticipants
            .Where(p => p.AccountId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (startedActive.Count > 0)
        {
            await db.Challenges
                .Where(c => startedActive.Contains(c.Id)
                    && !db.ChallengeParticipants.Any(p => p.ChallengeId == c.Id
                        && p.State == ChallengeParticipantState.Active))
                .ExecuteUpdateAsync(s => s
                        .SetProperty(c => c.CancelledAtUtc, (DateTime?)now)
                        .SetProperty(c => c.CancelReason, ChallengeCancelReasons.NoActiveParticipants),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        // 7. La FK del organizador no tiene cascada.
        await db.Challenges
            .Where(c => c.OrganizerId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.OrganizerId, (Guid?)null), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Inserta el reto y sus filas y, después (en la misma transacción), comprueba las amistades y el límite de retos
    /// abiertos del organizador contando ya el nuevo. Antes reclama la fila de la cuenta para serializar sus límites.
    /// </summary>
    private async Task<ChallengesFailure> CreateInTransactionAsync(
        Guid accountId,
        Guid challengeId,
        NewChallenge input,
        ChallengePeriod period,
        DateTime now,
        CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (await LockAccountAsync(accountId, cancellationToken).ConfigureAwait(false) == 0)
            {
                return ChallengesFailure.UnknownAccount;
            }

            var names = await GetDisplayNamesAsync([accountId, .. input.InviteeIds], cancellationToken).ConfigureAwait(false);
            if (input.InviteeIds.Any(id => !names.ContainsKey(id)))
            {
                return ChallengesFailure.NotFriends;
            }

            db.Challenges.Add(new Challenge
            {
                Id = challengeId,
                OrganizerId = accountId,
                Title = input.Title,
                StartDate = input.StartDate,
                TimeZoneId = input.TimeZoneId,
                StartUtc = period.StartUtc,
                EndUtc = period.EndUtc,
                SubmissionClosesUtc = period.SubmissionClosesUtc,
                CreatedAtUtc = now
            });
            db.ChallengeParticipants.Add(new ChallengeParticipant
            {
                ChallengeId = challengeId,
                Id = Guid.CreateVersion7(now),
                AccountId = accountId,
                DisplayNameSnapshot = names[accountId],
                IsOrganizer = true,
                State = ChallengeParticipantState.Active,
                GoalMinutes = input.GoalMinutes,
                InvitedAtUtc = now,
                JoinedAtUtc = now
            });
            foreach (var inviteeId in input.InviteeIds)
            {
                db.ChallengeParticipants.Add(NewInvitation(challengeId, inviteeId, names[inviteeId], now));
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();

            if (!await AreVisibleFriendsAsync(accountId, input.InviteeIds, cancellationToken).ConfigureAwait(false))
            {
                // Sin Commit: el reto se descarta.
                return ChallengesFailure.NotFriends;
            }

            if (await CountOpenChallengesAsync(accountId, now, cancellationToken).ConfigureAwait(false)
                > options.Value.MaxOpenChallengesPerAccount)
            {
                return ChallengesFailure.ChallengeLimit;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ChallengesFailure.None;
        }
    }

    private async Task<ChallengesFailure> InviteInTransactionAsync(
        Guid accountId, Guid challengeId, IReadOnlyList<Guid> inviteeIds, CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return failure;
        }

        var me = snapshot.FindAccount(accountId)!;
        if (!me.IsOrganizer)
        {
            return ChallengesFailure.Forbidden;
        }

        var status = snapshot.GetStatus(now);
        if (status != ChallengeStatus.Pending)
        {
            return NotPendingFailure(status);
        }

        var names = await GetDisplayNamesAsync(inviteeIds, cancellationToken).ConfigureAwait(false);
        if (inviteeIds.Any(id => !names.ContainsKey(id)))
        {
            return ChallengesFailure.NotFriends;
        }

        var ids = inviteeIds.Select(id => (Guid?)id).ToList();
        var existing = await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && ids.Contains(p.AccountId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var changed = new List<Guid>();
        foreach (var inviteeId in inviteeIds)
        {
            var row = existing.Find(p => p.AccountId == inviteeId);
            if (row is null)
            {
                db.ChallengeParticipants.Add(NewInvitation(challengeId, inviteeId, names[inviteeId], now));
                changed.Add(inviteeId);
            }
            else if (row.State is ChallengeParticipantState.Declined or ChallengeParticipantState.Revoked
                     or ChallengeParticipantState.Left)
            {
                row.State = ChallengeParticipantState.Invited;
                row.DisplayNameSnapshot = names[inviteeId];
                row.GoalMinutes = null;
                row.InvitedAtUtc = now;
                row.JoinedAtUtc = null;
                row.LeftAtUtc = null;
                changed.Add(inviteeId);
            }
        }

        if (changed.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();

            var occupied = await db.ChallengeParticipants
                .CountAsync(p => p.ChallengeId == challengeId && (p.State == ChallengeParticipantState.Invited
                    || p.State == ChallengeParticipantState.Active), cancellationToken)
                .ConfigureAwait(false);
            if (occupied > options.Value.MaxParticipants)
            {
                return ChallengesFailure.ParticipantLimit;
            }

            if (!await AreVisibleFriendsAsync(accountId, changed, cancellationToken).ConfigureAwait(false))
            {
                return ChallengesFailure.NotFriends;
            }
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        if (changed.Count > 0)
        {
            LogInvited(challengeId, accountId, changed.Count);
        }

        return ChallengesFailure.None;
    }

    private async Task<ChallengesFailure> RevokeInTransactionAsync(
        Guid accountId, Guid challengeId, Guid inviteeId, CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return failure;
        }

        if (!snapshot.FindAccount(accountId)!.IsOrganizer)
        {
            return ChallengesFailure.Forbidden;
        }

        var status = snapshot.GetStatus(now);
        if (status != ChallengeStatus.Pending)
        {
            return NotPendingFailure(status);
        }

        await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId == inviteeId
                && p.State == ChallengeParticipantState.Invited)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.State, ChallengeParticipantState.Revoked), cancellationToken)
            .ConfigureAwait(false);

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return ChallengesFailure.None;
    }

    private async Task<ChallengesFailure> AcceptInTransactionAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(
                accountId, challengeId, cancellationToken, lockAccountFirst: true)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return failure;
        }

        var me = snapshot.FindAccount(accountId)!;
        if (me.State == ChallengeParticipantState.Active)
        {
            // Ya aceptada (reintento): sin cambios.
            await CommitAsync(cancellationToken).ConfigureAwait(false);
            return ChallengesFailure.None;
        }

        if (me.State != ChallengeParticipantState.Invited)
        {
            return ChallengesFailure.NotFound;
        }

        var status = snapshot.GetStatus(now);
        if (status != ChallengeStatus.Pending)
        {
            return NotPendingFailure(status);
        }

        if (snapshot.Challenge.OrganizerId is not { } organizerId)
        {
            return ChallengesFailure.NotFound;
        }

        var block = await SocialQueries.GetBlockDirectionAsync(db, accountId, organizerId, cancellationToken)
            .ConfigureAwait(false);
        if (block != BlockDirection.None)
        {
            return block == BlockDirection.BlockedByMe
                ? ChallengesFailure.AccountBlocked
                : ChallengesFailure.BlockedByAccount;
        }

        await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId == accountId
                && p.State == ChallengeParticipantState.Invited)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.State, ChallengeParticipantState.Active)
                    .SetProperty(p => p.GoalMinutes, (int?)goalMinutes)
                    .SetProperty(p => p.JoinedAtUtc, (DateTime?)now),
                cancellationToken)
            .ConfigureAwait(false);

        if (await CountOpenChallengesAsync(accountId, now, cancellationToken).ConfigureAwait(false)
            > options.Value.MaxOpenChallengesPerAccount)
        {
            // Sin Commit: la invitación sigue pendiente.
            return ChallengesFailure.ChallengeLimit;
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        LogAccepted(challengeId, accountId);
        return ChallengesFailure.None;
    }

    private async Task<ChallengesFailure> UpdateGoalInTransactionAsync(
        Guid accountId, Guid challengeId, int goalMinutes, CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return failure;
        }

        if (snapshot.FindAccount(accountId)!.State != ChallengeParticipantState.Active)
        {
            return ChallengesFailure.Forbidden;
        }

        var status = snapshot.GetStatus(now);
        if (status != ChallengeStatus.Pending)
        {
            return NotPendingFailure(status);
        }

        await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId == accountId
                && p.State == ChallengeParticipantState.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.GoalMinutes, (int?)goalMinutes), cancellationToken)
            .ConfigureAwait(false);

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        return ChallengesFailure.None;
    }

    /// <summary>
    /// Baja del participante. Si no organiza y el reto está en <c>pending</c>, devuelve además la vista de quien sale
    /// (<see cref="ChallengeProjection.BuildLeftBeforeStart"/>): tras la confirmación ya no puede leer el reto.
    /// </summary>
    private async Task<(ChallengesFailure Failure, ChallengeDto? LeaverView)> LeaveInTransactionAsync(
        Guid accountId, Guid challengeId, CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return (failure, null);
        }

        var me = snapshot.FindAccount(accountId)!;
        if (me.State == ChallengeParticipantState.Left)
        {
            await CommitAsync(cancellationToken).ConfigureAwait(false);
            return (ChallengesFailure.None, null);
        }

        if (me.State != ChallengeParticipantState.Active)
        {
            return (ChallengesFailure.Forbidden, null);
        }

        var status = snapshot.GetStatus(now);
        if (status is not (ChallengeStatus.Pending or ChallengeStatus.Active))
        {
            return (ChallengesFailure.ChallengeEnded, null);
        }

        // Con el reto ya empezado (active, p. ej. StartSettled con este reloj algo atrasado) la baja nunca queda antes del
        // inicio: contaría como baja previa (LeftBeforeStart), ocultaría el reto y la respuesta sería 404.
        var leftAtUtc = status == ChallengeStatus.Active && now < snapshot.Challenge.StartUtc
            ? snapshot.Challenge.StartUtc
            : now;
        await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId == accountId
                && p.State == ChallengeParticipantState.Active)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.State, ChallengeParticipantState.Left)
                    .SetProperty(p => p.LeftAtUtc, (DateTime?)leftAtUtc),
                cancellationToken)
            .ConfigureAwait(false);

        string? cancelReason = null;
        if (status == ChallengeStatus.Pending && me.IsOrganizer)
        {
            cancelReason = ChallengeCancelReasons.OrganizerLeft;
        }
        else if (status == ChallengeStatus.Active
                 && !await db.ChallengeParticipants
                     .AnyAsync(p => p.ChallengeId == challengeId && p.State == ChallengeParticipantState.Active,
                         cancellationToken)
                     .ConfigureAwait(false))
        {
            cancelReason = ChallengeCancelReasons.NoActiveParticipants;
        }

        if (cancelReason is not null)
        {
            await CancelAsync(challengeId, leftAtUtc, cancelReason, cancellationToken).ConfigureAwait(false);
        }

        await CommitAsync(cancellationToken).ConfigureAwait(false);
        LogLeft(challengeId, accountId);
        if (cancelReason is not null)
        {
            LogCancelled(challengeId, cancelReason);
        }

        var leaverView = status == ChallengeStatus.Pending && !me.IsOrganizer
            ? ChallengeProjection.BuildLeftBeforeStart(snapshot, me, now)
            : null;
        return (ChallengesFailure.None, leaverView);
    }

    /// <summary>
    /// Borra las filas del dispositivo, guarda las sesiones que tocan el periodo y no existen ya desde otro dispositivo
    /// y devuelve la unión del participante. Una violación de unicidad (mismo envío simultáneo) se propaga.
    /// </summary>
    private async Task<SubmitOutcome> SubmitInTransactionAsync(
        Guid accountId,
        Guid challengeId,
        Guid deviceId,
        IReadOnlyList<ChallengeSession> sessions,
        CancellationToken cancellationToken)
    {
        var (snapshot, failure, now) = await LockAndLoadAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return new SubmitOutcome(0, failure);
        }

        var challenge = snapshot.Challenge;
        var status = snapshot.GetStatus(now);
        if (status == ChallengeStatus.Pending)
        {
            return new SubmitOutcome(0, ChallengesFailure.ChallengeNotStarted);
        }

        if (status is not (ChallengeStatus.Active or ChallengeStatus.Grading)
            || now >= challenge.SubmissionClosesUtc
            || snapshot.FindAccount(accountId)!.State != ChallengeParticipantState.Active)
        {
            return new SubmitOutcome(0, ChallengesFailure.SubmissionClosed);
        }

        await db.ChallengeContributions
            .Where(c => c.ChallengeId == challengeId && c.UserId == accountId && c.DeviceId == deviceId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        var fromOtherDevices = await db.ChallengeContributions
            .AsNoTracking()
            .Where(c => c.ChallengeId == challengeId && c.UserId == accountId)
            .Select(c => c.SessionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var known = fromOtherDevices.ToHashSet();

        foreach (var session in sessions)
        {
            var counted = ChallengeMath.CountedSeconds(
                session.StartedAtUtc, session.DurationSeconds, challenge.StartUtc, challenge.EndUtc);
            if (counted <= 0 || !known.Add(session.SessionId))
            {
                continue;
            }

            db.ChallengeContributions.Add(new ChallengeContribution
            {
                ChallengeId = challengeId,
                UserId = accountId,
                SessionId = session.SessionId,
                DeviceId = deviceId,
                StartedAtUtc = session.StartedAtUtc,
                DurationSeconds = session.DurationSeconds,
                CountedSeconds = counted,
                ReceivedAtUtc = now
            });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();

        var seconds = await ComputeLiveSecondsAsync([challenge], cancellationToken).ConfigureAwait(false);
        await CommitAsync(cancellationToken).ConfigureAwait(false);

        return new SubmitOutcome(
            seconds.TryGetValue((challengeId, accountId), out var total) ? total : 0,
            ChallengesFailure.None);
    }

    /// <summary>
    /// Ejecuta una escritura sobre un reto: guarda antes el inicio o la consolidación si tocan, la ejecuta en una
    /// transacción (con la estrategia de reintentos y reintentando ante una violación de unicidad simultánea) y
    /// responde con el reto actualizado.
    /// </summary>
    private async Task<ChallengesResult<ChallengeDto>> WriteAsync(
        Guid accountId,
        Guid challengeId,
        Func<CancellationToken, Task<ChallengesFailure>> operation,
        ChallengesFailure onForeignKey,
        CancellationToken cancellationToken)
    {
        var failure = await WriteCoreAsync(accountId, challengeId, operation, onForeignKey, cancellationToken)
            .ConfigureAwait(false);
        return failure == ChallengesFailure.None
            ? await BuildResultAsync(accountId, challengeId, cancellationToken).ConfigureAwait(false)
            : ChallengesResult<ChallengeDto>.Fail(failure);
    }

    /// <summary>
    /// Parte transaccional de <see cref="WriteAsync"/>. La operación toma la hora de <see cref="LockAndLoadAsync"/>
    /// (después de esperar el bloqueo), no la de aquí: la espera puede cruzar el inicio del reto.
    /// </summary>
    private async Task<ChallengesFailure> WriteCoreAsync(
        Guid accountId,
        Guid challengeId,
        Func<CancellationToken, Task<ChallengesFailure>> operation,
        ChallengesFailure onForeignKey,
        CancellationToken cancellationToken)
    {
        await SettleIfDueAsync(challengeId, UtcNow(), cancellationToken).ConfigureAwait(false);

        var strategy = db.Database.CreateExecutionStrategy();
        ChallengesFailure failure;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                failure = await strategy.ExecuteAsync(
                    async ct =>
                    {
                        db.ChangeTracker.Clear();
                        try
                        {
                            return await operation(ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            // Sin Commit (fallo de una comprobación o excepción): se revierte.
                            await RollbackPendingAsync().ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (attempt < MaxAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // Otra petición creó a la vez la misma fila (p. ej. dos invitaciones a la misma cuenta): se reintenta.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                failure = await AccountExistsAsync(accountId, cancellationToken).ConfigureAwait(false)
                    ? onForeignKey
                    : ChallengesFailure.UnknownAccount;
                break;
            }
        }

        return failure;
    }

    /// <summary>
    /// Abre la transacción, escribe primero en la fila del reto (serializa las operaciones sobre él) y carga sus filas.
    /// Con <paramref name="lockAccountFirst"/> reclama antes la fila de la cuenta (<see cref="ChallengesFailure.UnknownAccount"/>
    /// si ya no existe), en el mismo orden que la creación.
    /// Devuelve <c>null</c> con <see cref="ChallengesFailure.NotFound"/> si no existe o no es visible para la cuenta.
    /// <c>Now</c> se toma ya con el bloqueo obtenido: todas las comprobaciones de estado de la operación deben usarla
    /// (una hora anterior a la espera podría dejar entrar, como <c>pending</c>, una escritura posterior al inicio).
    /// La transacción queda abierta en <c>db.Database.CurrentTransaction</c>: el llamador confirma con
    /// <see cref="CommitAsync"/> y, si no, <see cref="WriteAsync"/> la revierte.
    /// </summary>
    private async Task<(ChallengeSnapshot? Snapshot, ChallengesFailure Failure, DateTime Now)> LockAndLoadAsync(
        Guid accountId, Guid challengeId, CancellationToken cancellationToken, bool lockAccountFirst = false)
    {
        await RollbackPendingAsync().ConfigureAwait(false);
        await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Mismo orden que al crear (cuenta → reto) para no interbloquear con un Create simultáneo.
        if (lockAccountFirst && await LockAccountAsync(accountId, cancellationToken).ConfigureAwait(false) == 0)
        {
            await RollbackPendingAsync().ConfigureAwait(false);
            return (null, ChallengesFailure.UnknownAccount, default);
        }

        var locked = await db.Challenges
            .Where(c => c.Id == challengeId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.StartSettled, c => c.StartSettled), cancellationToken)
            .ConfigureAwait(false);
        if (locked == 0)
        {
            await RollbackPendingAsync().ConfigureAwait(false);
            return (null, ChallengesFailure.NotFound, default);
        }

        // Hora tomada con el reto ya bloqueado: lo que pasara mientras se esperaba (p. ej. el inicio) ya cuenta.
        var now = UtcNow();
        var snapshots = await LoadSnapshotsAsync([challengeId], now, withSeconds: false, cancellationToken, currentNames: false)
            .ConfigureAwait(false);
        var snapshot = snapshots.GetValueOrDefault(challengeId);
        var me = snapshot?.FindAccount(accountId);
        if (snapshot is null || me is null
            || !ChallengeProjection.IsVisible(me, snapshot.Challenge.StartUtc, snapshot.GetStatus(now)))
        {
            await RollbackPendingAsync().ConfigureAwait(false);
            return (null, ChallengesFailure.NotFound, default);
        }

        return (snapshot, ChallengesFailure.None, now);
    }

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Revierte y libera la transacción abierta, si la hay (fallo de validación o intento anterior).</summary>
    private async Task RollbackPendingAsync()
    {
        if (db.Database.CurrentTransaction is { } transaction)
        {
            // Sin token: la reversión debe completarse aunque la petición se haya cancelado.
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Guarda el inicio o la consolidación si ya tocan (cada uno en su transacción).</summary>
    private async Task SettleIfDueAsync(Guid challengeId, DateTime now, CancellationToken cancellationToken)
    {
        var state = await db.Challenges
            .AsNoTracking()
            .Where(c => c.Id == challengeId)
            .Select(c => new { c.StartUtc, c.StartSettled, c.SubmissionClosesUtc, c.CancelledAtUtc, c.ConsolidatedAtUtc })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (state is null || state.CancelledAtUtc is not null || state.ConsolidatedAtUtc is not null)
        {
            return;
        }

        var startDue = now >= state.StartUtc && !state.StartSettled;
        var closeDue = now >= state.SubmissionClosesUtc;
        if (!startDue && !closeDue)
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
                    await SettleCoreAsync(challengeId, now, ct).ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sin abrir transacción: (1) tras el inicio, reclama la comprobación (<see cref="Challenge.StartSettled"/>) y, si
    /// había menos de 2 activos, cancela con <c>not_enough_participants</c>; (2) tras el cierre, reclama la
    /// consolidación con un UPDATE condicional (solo una petición lo consigue) y guarda los segundos finales, la
    /// instantánea de los nombres y el resultado. Idempotente.
    /// </summary>
    private async Task SettleCoreAsync(Guid challengeId, DateTime now, CancellationToken cancellationToken)
    {
        var startClaimed = await db.Challenges
            .Where(c => c.Id == challengeId && !c.StartSettled && c.CancelledAtUtc == null
                && c.ConsolidatedAtUtc == null && c.StartUtc <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.StartSettled, true), cancellationToken)
            .ConfigureAwait(false);
        if (startClaimed > 0)
        {
            var startUtc = await db.Challenges
                .Where(c => c.Id == challengeId)
                .Select(c => c.StartUtc)
                .SingleAsync(cancellationToken)
                .ConfigureAwait(false);
            var activeAtStart = await db.ChallengeParticipants
                .CountAsync(p => p.ChallengeId == challengeId && (p.State == ChallengeParticipantState.Active
                    || (p.State == ChallengeParticipantState.Left && p.LeftAtUtc >= startUtc)), cancellationToken)
                .ConfigureAwait(false);
            if (activeAtStart < ChallengeMath.MinParticipantsAtStart)
            {
                await CancelAsync(challengeId, startUtc, ChallengeCancelReasons.NotEnoughParticipants, cancellationToken)
                    .ConfigureAwait(false);
                LogCancelled(challengeId, ChallengeCancelReasons.NotEnoughParticipants);
                return;
            }
        }

        var consolidationClaimed = await db.Challenges
            .Where(c => c.Id == challengeId && c.StartSettled && c.CancelledAtUtc == null
                && c.ConsolidatedAtUtc == null && c.SubmissionClosesUtc <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsolidatedAtUtc, (DateTime?)now), cancellationToken)
            .ConfigureAwait(false);
        if (consolidationClaimed == 0)
        {
            return;
        }

        db.ChangeTracker.Clear();
        var challenge = await db.Challenges.SingleAsync(c => c.Id == challengeId, cancellationToken).ConfigureAwait(false);
        var participants = await db.ChallengeParticipants
            .Where(p => p.ChallengeId == challengeId && p.AccountId != null
                && (p.State == ChallengeParticipantState.Active || p.State == ChallengeParticipantState.Left))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var names = await GetDisplayNamesAsync(
            participants.Select(p => p.AccountId!.Value).ToList(), cancellationToken).ConfigureAwait(false);
        var seconds = await ComputeLiveSecondsAsync([challenge], cancellationToken).ConfigureAwait(false);

        foreach (var participant in participants)
        {
            var accountId = participant.AccountId!.Value;
            participant.FinalSeconds = seconds.TryGetValue((challengeId, accountId), out var total) ? total : 0;
            if (names.TryGetValue(accountId, out var name))
            {
                participant.DisplayNameSnapshot = name;
            }
        }

        var active = participants.Where(p => p.State == ChallengeParticipantState.Active).ToList();
        if (active.Count == 0)
        {
            // No debería ocurrir (la última baja cancela), pero un reto sin activos no se consolida.
            challenge.ConsolidatedAtUtc = null;
            challenge.CancelledAtUtc = now;
            challenge.CancelReason = ChallengeCancelReasons.NoActiveParticipants;
        }
        else
        {
            challenge.Succeeded = active.All(p => ChallengeMath.IsMet(p.GoalMinutes, p.FinalSeconds ?? 0));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        LogConsolidated(challengeId, challenge.Succeeded == true);
    }

    private Task<int> CancelAsync(Guid challengeId, DateTime cancelledAtUtc, string reason, CancellationToken cancellationToken) =>
        db.Challenges
            .Where(c => c.Id == challengeId && c.CancelledAtUtc == null)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.CancelledAtUtc, (DateTime?)cancelledAtUtc)
                    .SetProperty(c => c.CancelReason, reason),
                cancellationToken);

    /// <summary>
    /// Retos no terminados (<c>pending</c>, <c>active</c>, <c>grading</c>) en los que la cuenta está activa. Un reto
    /// empezado cuyo inicio aún no se comprobó cuenta solo si tenía al menos 2 activos al inicio.
    /// </summary>
    private Task<int> CountOpenChallengesAsync(Guid accountId, DateTime now, CancellationToken cancellationToken) =>
        db.ChallengeParticipants
            .Where(p => p.AccountId == accountId && p.State == ChallengeParticipantState.Active)
            .Select(p => p.Challenge!)
            .CountAsync(c => c.CancelledAtUtc == null && c.ConsolidatedAtUtc == null && c.SubmissionClosesUtc > now
                && (c.StartUtc > now || c.StartSettled
                    || db.ChallengeParticipants.Count(q => q.ChallengeId == c.Id
                        && (q.State == ChallengeParticipantState.Active
                            || (q.State == ChallengeParticipantState.Left && q.LeftAtUtc >= c.StartUtc)))
                    >= ChallengeMath.MinParticipantsAtStart),
                cancellationToken);

    /// <summary>
    /// Escribe en la fila de la cuenta sin cambiarla: serializa las comprobaciones de su límite de retos entre
    /// peticiones simultáneas. Devuelve 0 si la cuenta ya no existe.
    /// </summary>
    private Task<int> LockAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users
            .Where(u => u.Id == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ConcurrencyStamp, u => u.ConcurrencyStamp), cancellationToken);

    private async Task<bool> AreVisibleFriendsAsync(
        Guid accountId, IEnumerable<Guid> otherIds, CancellationToken cancellationToken)
    {
        foreach (var otherId in otherIds)
        {
            if (!await SocialQueries.IsVisibleFriendAsync(db, accountId, otherId, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private Task<bool> AccountExistsAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.Id == accountId, cancellationToken);

    private Task<Dictionary<Guid, string>> GetDisplayNamesAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
    {
        var ids = accountIds.Distinct().ToList();
        return db.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
    }

    private async Task<ChallengesResult<ChallengeDto>> BuildResultAsync(
        Guid accountId, Guid challengeId, CancellationToken cancellationToken)
    {
        var dto = await BuildAsync(accountId, challengeId, UtcNow(), cancellationToken).ConfigureAwait(false);
        return dto is null
            ? ChallengesResult<ChallengeDto>.Fail(ChallengesFailure.NotFound)
            : ChallengesResult<ChallengeDto>.Success(dto);
    }

    private async Task<ChallengeDto?> BuildAsync(
        Guid accountId, Guid challengeId, DateTime now, CancellationToken cancellationToken)
    {
        var snapshots = await LoadSnapshotsAsync([challengeId], now, withSeconds: true, cancellationToken)
            .ConfigureAwait(false);
        return snapshots.TryGetValue(challengeId, out var snapshot)
            ? ChallengeProjection.Build(snapshot, accountId, now)
            : null;
    }

    /// <summary>
    /// Retos, sus filas (con el nombre actual o la instantánea) y, si <paramref name="withSeconds"/>, los segundos en
    /// vivo de los empezados sin consolidar. Tres consultas para todos los retos. Con <paramref name="currentNames"/> en
    /// <c>false</c> usa siempre la instantánea del nombre y no lee <c>AspNetUsers</c> (comprobaciones dentro de una escritura).
    /// </summary>
    private async Task<Dictionary<Guid, ChallengeSnapshot>> LoadSnapshotsAsync(
        IReadOnlyCollection<Guid> challengeIds,
        DateTime now,
        bool withSeconds,
        CancellationToken cancellationToken,
        bool currentNames = true)
    {
        var result = new Dictionary<Guid, ChallengeSnapshot>();
        if (challengeIds.Count == 0)
        {
            return result;
        }

        var ids = challengeIds.ToList();
        var challenges = await db.Challenges
            .AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var source = db.ChallengeParticipants.AsNoTracking().Where(p => ids.Contains(p.ChallengeId));
        // Dentro de una escritura (sin nombres actuales) no se lee AspNetUsers: en SQL Server sin READ_COMMITTED_SNAPSHOT,
        // leer la fila de una cuenta que otra petición tiene reclamada (LockAccountAsync) mientras esta espera la fila
        // del reto que tenemos nosotros es un interbloqueo seguro (p. ej. varias aceptaciones a la vez).
        var projected = currentNames
            ? source.Select(p => new
            {
                p.ChallengeId,
                View = new ChallengeParticipantView(
                    p.Id,
                    p.AccountId,
                    p.AccountId != null ? p.Account!.DisplayName : p.DisplayNameSnapshot,
                    p.IsOrganizer,
                    p.State,
                    p.GoalMinutes,
                    p.InvitedAtUtc,
                    p.JoinedAtUtc,
                    p.LeftAtUtc,
                    p.FinalSeconds)
            })
            : source.Select(p => new
            {
                p.ChallengeId,
                View = new ChallengeParticipantView(
                    p.Id,
                    p.AccountId,
                    p.DisplayNameSnapshot,
                    p.IsOrganizer,
                    p.State,
                    p.GoalMinutes,
                    p.InvitedAtUtc,
                    p.JoinedAtUtc,
                    p.LeftAtUtc,
                    p.FinalSeconds)
            });
        var participants = (await projected.ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(p => p.ChallengeId, p => p.View);

        var live = withSeconds
            ? await ComputeLiveSecondsAsync(
                challenges.Where(c => c.ConsolidatedAtUtc is null && now >= c.StartUtc).ToList(),
                cancellationToken).ConfigureAwait(false)
            : new Dictionary<(Guid ChallengeId, Guid AccountId), int>();

        foreach (var challenge in challenges)
        {
            var seconds = live
                .Where(e => e.Key.ChallengeId == challenge.Id)
                .ToDictionary(e => e.Key.AccountId, e => e.Value);
            result[challenge.Id] = new ChallengeSnapshot(challenge, participants[challenge.Id].ToList(), seconds);
        }

        return result;
    }

    /// <summary>Unión de las contribuciones de cada participante dentro del periodo de cada reto.</summary>
    private async Task<Dictionary<(Guid ChallengeId, Guid AccountId), int>> ComputeLiveSecondsAsync(
        IReadOnlyCollection<Challenge> challenges, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(Guid, Guid), int>();
        if (challenges.Count == 0)
        {
            return result;
        }

        var ids = challenges.Select(c => c.Id).ToList();
        var rows = await db.ChallengeContributions
            .AsNoTracking()
            .Where(c => ids.Contains(c.ChallengeId))
            .Select(c => new { c.ChallengeId, c.UserId, c.StartedAtUtc, c.DurationSeconds })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var periods = challenges.ToDictionary(c => c.Id);
        foreach (var group in rows.GroupBy(r => (r.ChallengeId, r.UserId)))
        {
            var period = periods[group.Key.ChallengeId];
            result[group.Key] = ChallengeMath.UnionSeconds(
                group.Select(r => new SessionInterval(r.StartedAtUtc, r.DurationSeconds)),
                period.StartUtc,
                period.EndUtc);
        }

        return result;
    }

    private static ChallengeParticipant NewInvitation(Guid challengeId, Guid accountId, string displayName, DateTime now) =>
        new()
        {
            ChallengeId = challengeId,
            Id = Guid.CreateVersion7(now),
            AccountId = accountId,
            DisplayNameSnapshot = displayName,
            State = ChallengeParticipantState.Invited,
            InvitedAtUtc = now
        };

    /// <summary>Fallo de una operación reservada a <c>pending</c>: en curso o ya terminado/cancelado.</summary>
    private static ChallengesFailure NotPendingFailure(ChallengeStatus status) =>
        status == ChallengeStatus.Active ? ChallengesFailure.ChallengeStarted : ChallengesFailure.ChallengeEnded;

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    private readonly record struct SubmitOutcome(int Seconds, ChallengesFailure Failure);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Reto {ChallengeId} creado por {AccountId} con {InviteeCount} invitaciones.")]
    private partial void LogChallengeCreated(Guid challengeId, Guid accountId, int inviteeCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reto {ChallengeId}: {AccountId} invitó a {Count} cuentas.")]
    private partial void LogInvited(Guid challengeId, Guid accountId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reto {ChallengeId}: {AccountId} aceptó la invitación.")]
    private partial void LogAccepted(Guid challengeId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reto {ChallengeId}: {AccountId} lo abandonó.")]
    private partial void LogLeft(Guid challengeId, Guid accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reto {ChallengeId} cancelado ({Reason}).")]
    private partial void LogCancelled(Guid challengeId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reto {ChallengeId} consolidado (conseguido: {Succeeded}).")]
    private partial void LogConsolidated(Guid challengeId, bool succeeded);
}
