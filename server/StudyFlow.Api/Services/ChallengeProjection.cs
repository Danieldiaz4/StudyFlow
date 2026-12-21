using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>
/// Fila de participante leída para responder. <see cref="DisplayName"/> es el nombre actual de la cuenta o, si se
/// borró, la instantánea guardada.
/// </summary>
public sealed record ChallengeParticipantView(
    Guid Id,
    Guid? AccountId,
    string DisplayName,
    bool IsOrganizer,
    ChallengeParticipantState State,
    int? GoalMinutes,
    DateTime InvitedAtUtc,
    DateTime? JoinedAtUtc,
    DateTime? LeftAtUtc,
    int? FinalSeconds);

/// <summary>
/// Datos de un reto para responder: el reto, sus filas y los segundos en vivo por cuenta (unión de sus contribuciones;
/// vacío si está consolidado, porque entonces manda <see cref="ChallengeParticipantView.FinalSeconds"/>).
/// </summary>
public sealed record ChallengeSnapshot(
    Challenge Challenge,
    IReadOnlyList<ChallengeParticipantView> Participants,
    IReadOnlyDictionary<Guid, int> LiveSeconds)
{
    /// <summary>Activos al llegar el inicio (para el estado derivado).</summary>
    public int ActiveAtStart =>
        Participants.Count(p => ChallengeMath.WasActiveAtStart(p.State, p.LeftAtUtc, Challenge.StartUtc));

    public ChallengeStatus GetStatus(DateTime nowUtc) => ChallengeMath.GetStatus(Challenge, ActiveAtStart, nowUtc);

    public ChallengeParticipantView? FindAccount(Guid accountId) =>
        Participants.FirstOrDefault(p => p.AccountId == accountId);
}

/// <summary>Construcción pura de los DTO de retos (visibilidad, orden y recuentos).</summary>
public static class ChallengeProjection
{
    /// <summary>
    /// Si la cuenta puede ver el reto: participa (activa, con baja tras el inicio u organizador que salió) o tiene una
    /// invitación vigente (solo antes del inicio). Rechazados, retirados, bajas antes del inicio e invitaciones
    /// caducadas responden como inexistentes.
    /// </summary>
    public static bool IsVisible(ChallengeParticipantView me, DateTime startUtc, ChallengeStatus status) => me.State switch
    {
        ChallengeParticipantState.Active => true,
        ChallengeParticipantState.Left => !ChallengeMath.LeftBeforeStart(me.State, me.IsOrganizer, me.LeftAtUtc, startUtc),
        ChallengeParticipantState.Invited => status == ChallengeStatus.Pending,
        _ => false
    };

    /// <summary>
    /// DTO del reto visto por <paramref name="viewerId"/>; <c>null</c> si no puede verlo. Los participantes
    /// <c>invited</c>, <c>declined</c> y <c>revoked</c> solo se devuelven al organizador y a sí mismos; las invitaciones
    /// caducadas (tras el inicio) y las bajas antes del inicio (salvo el organizador) a nadie. Orden: organizador
    /// primero y luego por incorporación o invitación.
    /// </summary>
    public static ChallengeDto? Build(ChallengeSnapshot snapshot, Guid viewerId, DateTime nowUtc)
    {
        var challenge = snapshot.Challenge;
        var status = snapshot.GetStatus(nowUtc);
        var me = snapshot.FindAccount(viewerId);
        if (me is null || !IsVisible(me, challenge.StartUtc, status))
        {
            return null;
        }

        var consolidated = challenge.ConsolidatedAtUtc is not null;
        var started = nowUtc >= challenge.StartUtc;

        int SecondsOf(ChallengeParticipantView p)
        {
            if (consolidated)
            {
                return p.FinalSeconds ?? 0;
            }

            if (!started || p.AccountId is not { } accountId)
            {
                return 0;
            }

            return snapshot.LiveSeconds.TryGetValue(accountId, out var seconds) ? seconds : 0;
        }

        bool IsShown(ChallengeParticipantView p)
        {
            if (ChallengeMath.LeftBeforeStart(p.State, p.IsOrganizer, p.LeftAtUtc, challenge.StartUtc))
            {
                return false;
            }

            if (p.State is ChallengeParticipantState.Active or ChallengeParticipantState.Left)
            {
                return true;
            }

            if (p.State == ChallengeParticipantState.Invited && status != ChallengeStatus.Pending)
            {
                return false;
            }

            return me.IsOrganizer || p.AccountId == viewerId;
        }

        var participants = snapshot.Participants
            .Where(IsShown)
            .OrderByDescending(p => p.IsOrganizer)
            .ThenBy(p => p.JoinedAtUtc ?? p.InvitedAtUtc)
            .ThenBy(p => p.Id)
            .Select(p =>
            {
                var seconds = SecondsOf(p);
                return new ParticipantDto(
                    p.AccountId,
                    p.DisplayName,
                    ChallengeMath.ToStateName(p.State),
                    p.GoalMinutes,
                    seconds,
                    p.State == ChallengeParticipantState.Active && ChallengeMath.IsMet(p.GoalMinutes, seconds),
                    p.IsOrganizer,
                    p.AccountId == viewerId);
            })
            .ToList();

        var active = snapshot.Participants.Where(p => p.State == ChallengeParticipantState.Active).ToList();
        var metCount = active.Count(p => ChallengeMath.IsMet(p.GoalMinutes, SecondsOf(p)));
        var organizerName = snapshot.Participants.FirstOrDefault(p => p.IsOrganizer)?.DisplayName ?? string.Empty;

        return new ChallengeDto(
            challenge.Id,
            challenge.Title,
            ChallengeMath.ToStatusName(status),
            challenge.StartUtc,
            challenge.EndUtc,
            challenge.SubmissionClosesUtc,
            challenge.TimeZoneId,
            ChallengeMath.ToStateName(me.State),
            me.GoalMinutes,
            SecondsOf(me),
            active.Count,
            metCount,
            me.IsOrganizer,
            organizerName,
            status == ChallengeStatus.Succeeded && me.State == ChallengeParticipantState.Active,
            challenge.StartDate,
            ChallengeMath.GetCancelReason(challenge, status),
            status == ChallengeStatus.Grading,
            participants);
    }

    /// <summary>
    /// Respuesta a la baja antes del inicio de quien no organiza (<c>POST leave</c> → 200). Esa persona deja de ver el
    /// reto (<see cref="IsVisible"/>), así que no se usa <see cref="Build"/>: solo el reto tal como lo vio al ser
    /// invitada y su propia fila en <c>left</c>, sin el resto de participantes ni recuentos del grupo.
    /// </summary>
    /// <param name="me">Su fila leída antes de la baja (en la misma transacción).</param>
    public static ChallengeDto BuildLeftBeforeStart(ChallengeSnapshot snapshot, ChallengeParticipantView me, DateTime nowUtc)
    {
        var challenge = snapshot.Challenge;
        var status = snapshot.GetStatus(nowUtc);
        var organizerName = snapshot.Participants.FirstOrDefault(p => p.IsOrganizer)?.DisplayName ?? string.Empty;
        var left = ChallengeMath.ToStateName(ChallengeParticipantState.Left);

        return new ChallengeDto(
            challenge.Id,
            challenge.Title,
            ChallengeMath.ToStatusName(status),
            challenge.StartUtc,
            challenge.EndUtc,
            challenge.SubmissionClosesUtc,
            challenge.TimeZoneId,
            left,
            me.GoalMinutes,
            MySeconds: 0,
            ActiveCount: 0,
            MetCount: 0,
            IsOrganizer: false,
            organizerName,
            EarnedBadge: false,
            challenge.StartDate,
            ChallengeMath.GetCancelReason(challenge, status),
            IsProvisional: false,
            [new ParticipantDto(me.AccountId, me.DisplayName, left, me.GoalMinutes, 0, false, false, true)]);
    }

    public static ChallengeSummaryDto ToSummary(ChallengeDto dto) =>
        new(dto.Id, dto.Title, dto.Status, dto.StartUtc, dto.EndUtc, dto.SubmissionClosesUtc, dto.TimeZoneId,
            dto.MyState, dto.MyGoalMinutes, dto.MySeconds, dto.ActiveCount, dto.MetCount, dto.IsOrganizer,
            dto.OrganizerName, dto.EarnedBadge);
}
