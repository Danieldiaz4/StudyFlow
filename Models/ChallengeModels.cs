namespace StudyFlow.Models;

// Modelos de los retos cooperativos (etapa 4) para las pantallas. Solo viven en memoria. De otras cuentas solo llevan
// su accountId y su nombre visible; nunca temas, objetivos, notas ni el detalle de las sesiones. Las fechas son UTC.

/// <summary>Estado del reto (derivado de la hora del servidor al consultarlo).</summary>
public enum ChallengeStatus
{
    /// <summary>Antes del inicio: se puede invitar, aceptar y cambiar la meta.</summary>
    Pending,
    /// <summary>En curso.</summary>
    Active,
    /// <summary>Terminado, dentro de la ventana de envío de 48 h: resultado provisional.</summary>
    Grading,
    /// <summary>Consolidado: todos los participantes activos cumplieron su meta.</summary>
    Succeeded,
    /// <summary>Consolidado: alguien no llegó a su meta.</summary>
    Failed,
    /// <summary>Cancelado; ver <see cref="ChallengeDetail.CancelReason"/>.</summary>
    Cancelled
}

/// <summary>Estado de un participante (mismos valores que <c>ChallengeParticipant.State</c> en la API).</summary>
public enum ChallengeParticipantState
{
    /// <summary>Invitación pendiente.</summary>
    Invited = 1,
    /// <summary>Participa.</summary>
    Active = 2,
    /// <summary>Rechazó la invitación.</summary>
    Declined = 3,
    /// <summary>Ha abandonado: se excluye del resultado.</summary>
    Left = 4,
    /// <summary>El organizador retiró la invitación.</summary>
    Revoked = 5
}

/// <summary>Motivo de cancelación.</summary>
public enum ChallengeCancelReason
{
    /// <summary>El organizador salió antes del inicio.</summary>
    OrganizerLeft,
    /// <summary>Al empezar había menos de 2 participantes activos.</summary>
    NotEnoughParticipants,
    /// <summary>Abandonaron todos los participantes.</summary>
    NoActiveParticipants
}

/// <summary>Resumen de un reto en el que la cuenta participa o está invitada.</summary>
/// <param name="MyGoalMinutes">Meta propia; null si aún no se ha aceptado la invitación.</param>
/// <param name="MySeconds">Segundos propios contados por el servidor dentro del periodo.</param>
/// <param name="ActiveCount">Participantes activos (los que cuentan para el resultado).</param>
/// <param name="MetCount">Participantes activos que ya han cumplido su meta.</param>
/// <param name="OrganizerName">Nombre visible del organizador (vacío si el servidor no lo envía).</param>
/// <param name="EarnedBadge">true si esta cuenta obtuvo el distintivo «Reto conseguido».</param>
public sealed record ChallengeSummary(
    Guid Id,
    string Title,
    ChallengeStatus Status,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateTimeOffset SubmissionClosesUtc,
    string TimeZoneId,
    ChallengeParticipantState MyState,
    int? MyGoalMinutes,
    int MySeconds,
    int ActiveCount,
    int MetCount,
    bool IsOrganizer,
    string OrganizerName,
    bool EarnedBadge)
{
    /// <summary>Invitación pendiente de responder (aceptar o rechazar).</summary>
    public bool IsInvitation => MyState == ChallengeParticipantState.Invited && Status == ChallengeStatus.Pending;

    /// <summary>Invitado que ha salido antes del inicio: el servidor deja de mostrarle el reto (siguiente consulta: 404).</summary>
    public bool IsGuestLeftBeforeStart =>
        MyState == ChallengeParticipantState.Left && Status == ChallengeStatus.Pending && !IsOrganizer;

    /// <summary>Consolidado o cancelado: ya no cambia.</summary>
    public bool IsFinished => Status is ChallengeStatus.Succeeded or ChallengeStatus.Failed or ChallengeStatus.Cancelled;

    /// <summary>«En curso» en la lista: <c>pending</c>, <c>active</c> o <c>grading</c> y no es una invitación.</summary>
    public bool IsInProgress => !IsFinished && !IsInvitation;

    /// <summary>Minutos propios contados (redondeo hacia abajo).</summary>
    public int MyMinutes => MySeconds / 60;

    /// <summary>true si la cuenta participa y ya llegó a su meta.</summary>
    public bool HasMetMyGoal =>
        MyState == ChallengeParticipantState.Active && MyGoalMinutes is { } goal && MySeconds >= goal * 60;

    /// <summary>Progreso propio de 0 a 1 (0 sin meta).</summary>
    public double MyProgress => ChallengeProgress.Fraction(MySeconds, MyGoalMinutes);

    public override string ToString() => $"{nameof(ChallengeSummary)} {{ Id = {Id}, Status = {Status}, MyState = {MyState} }}";
}

/// <summary>
/// Participante tal como lo ve esta cuenta. Los invitados, rechazados y retirados solo aparecen para el organizador (y
/// para sí mismos). El orden es el del servidor: organizador primero y luego por llegada, nunca por minutos.
/// </summary>
/// <param name="AccountId">null si la cuenta se eliminó tras consolidarse el reto.</param>
/// <param name="GoalMinutes">null mientras la invitación está pendiente.</param>
/// <param name="Met">true si ha cumplido su meta.</param>
public sealed record ChallengeParticipant(
    Guid? AccountId,
    string DisplayName,
    ChallengeParticipantState State,
    int? GoalMinutes,
    int CountedSeconds,
    bool Met,
    bool IsOrganizer,
    bool IsMe)
{
    public int CountedMinutes => CountedSeconds / 60;

    /// <summary>Progreso de 0 a 1 respecto a su meta (0 sin meta).</summary>
    public double Progress => ChallengeProgress.Fraction(CountedSeconds, GoalMinutes);

    public override string ToString() => $"{nameof(ChallengeParticipant)} {{ AccountId = {AccountId}, State = {State}, IsMe = {IsMe} }}";
}

/// <summary>Detalle de un reto.</summary>
/// <param name="StartDate">Fecha de inicio en la zona del reto (<see cref="ChallengeSummary.TimeZoneId"/>).</param>
/// <param name="IsProvisional">true en <see cref="ChallengeStatus.Grading"/>: el resultado aún puede cambiar.</param>
public sealed record ChallengeDetail(
    ChallengeSummary Summary,
    DateOnly StartDate,
    ChallengeCancelReason? CancelReason,
    bool IsProvisional,
    IReadOnlyList<ChallengeParticipant> Participants)
{
    /// <summary>true si sale de la caché en memoria (sin consultar el servidor en esta llamada).</summary>
    public bool IsFromCache { get; init; }

    public Guid Id => Summary.Id;

    /// <summary>Participante de esta cuenta, si aparece en la lista.</summary>
    public ChallengeParticipant? Me => Participants.FirstOrDefault(p => p.IsMe);

    /// <summary>Participantes activos (los que cuentan para el resultado), en el orden del servidor.</summary>
    public IReadOnlyList<ChallengeParticipant> ActiveParticipants =>
        Participants.Where(p => p.State == ChallengeParticipantState.Active).ToArray();

    /// <summary>Invitaciones pendientes (solo las ve el organizador).</summary>
    public IReadOnlyList<ChallengeParticipant> PendingInvitations =>
        Participants.Where(p => p.State == ChallengeParticipantState.Invited).ToArray();

    /// <summary>El organizador puede invitar o retirar invitaciones (solo antes del inicio).</summary>
    public bool CanManageInvitations => Summary.IsOrganizer && Summary.Status == ChallengeStatus.Pending;

    /// <summary>Se puede aceptar o rechazar la invitación.</summary>
    public bool CanRespondToInvitation => Summary.IsInvitation;

    /// <summary>Se puede cambiar la meta propia (participante activo y antes del inicio).</summary>
    public bool CanChangeGoal =>
        Summary.MyState == ChallengeParticipantState.Active && Summary.Status == ChallengeStatus.Pending;

    /// <summary>Se puede abandonar (participante activo y antes del fin).</summary>
    public bool CanLeave =>
        Summary.MyState == ChallengeParticipantState.Active && Summary.Status is ChallengeStatus.Pending or ChallengeStatus.Active;

    /// <summary>Abandonar ahora cancela el reto para todos (organizador antes del inicio).</summary>
    public bool LeavingCancelsChallenge => Summary.IsOrganizer && Summary.Status == ChallengeStatus.Pending;

    public override string ToString() =>
        $"{nameof(ChallengeDetail)} {{ Id = {Id}, Status = {Summary.Status}, Participants = {Participants.Count}, IsFromCache = {IsFromCache} }}";
}

/// <summary>
/// Retos de la cuenta agrupados para la pantalla «Retos»: invitaciones pendientes, en curso (<c>pending</c>,
/// <c>active</c> y <c>grading</c>) y terminados (consolidados y cancelados, los más recientes primero).
/// </summary>
/// <param name="RetrievedAtUtc">Momento en que se consultó el servidor por última vez.</param>
public sealed record ChallengesOverview(
    IReadOnlyList<ChallengeSummary> Invitations,
    IReadOnlyList<ChallengeSummary> InProgress,
    IReadOnlyList<ChallengeSummary> Finished,
    DateTimeOffset RetrievedAtUtc)
{
    /// <summary>true si sale de la caché en memoria (sin consultar el servidor en esta llamada).</summary>
    public bool IsFromCache { get; init; }

    public int PendingInvitationCount => Invitations.Count;

    public bool IsEmpty => Invitations.Count == 0 && InProgress.Count == 0 && Finished.Count == 0;

    /// <summary>Agrupa y ordena: invitaciones e «En curso» por inicio; terminados del fin más reciente al más antiguo.</summary>
    public static ChallengesOverview From(IEnumerable<ChallengeSummary> items, DateTimeOffset retrievedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(items);
        var all = items.ToArray();
        return new ChallengesOverview(
            all.Where(c => c.IsInvitation).OrderBy(c => c.StartUtc).ThenBy(c => c.Id).ToArray(),
            all.Where(c => c.IsInProgress).OrderBy(c => c.StartUtc).ThenBy(c => c.Id).ToArray(),
            all.Where(c => c.IsFinished).OrderByDescending(c => c.EndUtc).ThenBy(c => c.Id).ToArray(),
            retrievedAtUtc);
    }

    public override string ToString() =>
        $"{nameof(ChallengesOverview)} {{ Invitations = {Invitations.Count}, InProgress = {InProgress.Count}, Finished = {Finished.Count}, IsFromCache = {IsFromCache} }}";
}

/// <summary>Fechas de inicio que se pueden elegir al crear un reto (en la zona del dispositivo).</summary>
public readonly record struct ChallengeStartDateRange(DateOnly Earliest, DateOnly Latest)
{
    public bool Contains(DateOnly date) => date >= Earliest && date <= Latest;
}

/// <summary>Cálculo de progreso compartido por los modelos.</summary>
public static class ChallengeProgress
{
    /// <summary>Fracción de 0 a 1 de <paramref name="seconds"/> sobre la meta; 0 sin meta válida.</summary>
    public static double Fraction(int seconds, int? goalMinutes) =>
        goalMinutes is { } goal && goal > 0 ? Math.Clamp(seconds / (goal * 60d), 0d, 1d) : 0d;
}
