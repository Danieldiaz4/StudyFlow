using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Services;

/// <summary>Fila de participante leída para responder, con el nombre visible actual de la cuenta.</summary>
public sealed record RoomParticipantView(
    Guid AccountId,
    string DisplayName,
    DateTime JoinedAtUtc,
    DateTime? LeftAtUtc,
    bool Removed,
    DateTime? LastSeenUtc)
{
    /// <summary>Dentro: no ha salido ni ha sido expulsada.</summary>
    public bool IsInside => LeftAtUtc is null && !Removed;
}

/// <summary>Sala, sus tramos (ordenados por índice) y sus filas de participante.</summary>
public sealed record RoomSnapshot(
    StudyRoom Room,
    IReadOnlyList<RoomRunSpan> Runs,
    IReadOnlyList<RoomParticipantView> Participants)
{
    public RoomPlan Plan => new(Room.StudyMinutes, Room.BreakMinutes, Room.Blocks);

    public RoomStatus Status => RoomMath.GetStatus(Room.EndedAtUtc is not null, Runs);

    public int InsideCount => Participants.Count(p => p.IsInside);

    public RoomParticipantView? Find(Guid accountId) => Participants.FirstOrDefault(p => p.AccountId == accountId);

    public bool IsOrganizer(Guid accountId) => Room.OrganizerId == accountId;
}

/// <summary>Quién puede ver una sala.</summary>
public enum RoomVisibility
{
    /// <summary>Solo quien está dentro (la regla general).</summary>
    Inside,

    /// <summary>También quien salió (respuesta de <c>leave</c>, idempotente). Las personas expulsadas nunca.</summary>
    Member
}

/// <summary>Visibilidad y construcción pura del <see cref="RoomDto"/>.</summary>
public static class RoomProjection
{
    /// <summary>
    /// Si <paramref name="viewerId"/> puede ver la sala: tiene fila, no fue expulsada, está dentro (o salió, con
    /// <see cref="RoomVisibility.Member"/>) y la sala no terminó hace más de <paramref name="retention"/>.
    /// </summary>
    public static bool IsVisible(
        RoomSnapshot snapshot, Guid viewerId, RoomVisibility visibility, DateTime nowUtc, TimeSpan retention)
    {
        var me = snapshot.Find(viewerId);
        if (me is null || me.Removed)
        {
            return false;
        }

        if (snapshot.Room.EndedAtUtc is { } endedAt && nowUtc >= endedAt + retention)
        {
            return false;
        }

        return visibility == RoomVisibility.Member || me.IsInside;
    }

    /// <summary>
    /// DTO de la sala visto por <paramref name="viewerId"/> a <paramref name="nowUtc"/> (los fines derivados ya deben
    /// estar consolidados). Solo incluye a los participantes dentro: organizador primero y luego por entrada.
    /// </summary>
    public static RoomDto Build(
        RoomSnapshot snapshot, Guid viewerId, DateTime nowUtc, string? code, TimeSpan presenceTimeout)
    {
        var room = snapshot.Room;
        var status = snapshot.Status;
        var at = room.EndedAtUtc is { } endedAt && endedAt < nowUtc ? endedAt : nowUtc;
        var phase = RoomMath.GetPhase(snapshot.Plan, status, RoomMath.Elapsed(snapshot.Runs, at));

        var participants = snapshot.Participants
            .Where(p => p.IsInside)
            .OrderByDescending(p => snapshot.IsOrganizer(p.AccountId))
            .ThenBy(p => p.JoinedAtUtc)
            .ThenBy(p => p.AccountId)
            .Select(p => new RoomParticipantDto(
                p.AccountId,
                p.DisplayName,
                snapshot.IsOrganizer(p.AccountId),
                p.AccountId == viewerId,
                RoomMath.GetPresence(status, phase.Kind, RoomMath.IsConnected(p.LastSeenUtc, nowUtc, presenceTimeout)),
                p.JoinedAtUtc))
            .ToList();

        return new RoomDto(
            room.Id,
            RoomMath.ToStatusName(status),
            room.EndReason,
            room.StudyMinutes,
            room.BreakMinutes,
            room.Blocks,
            room.CreatedAtUtc,
            room.StartedAtUtc,
            room.EndedAtUtc,
            room.CodeExpiresAtUtc,
            code,
            snapshot.IsOrganizer(viewerId),
            nowUtc,
            snapshot.Runs.Select(r => new RoomRunDto(r.StartUtc, r.EndUtc)).ToList(),
            new RoomPhaseDto(
                RoomMath.ToPhaseKindName(phase.Kind),
                phase.Block,
                phase.RemainingSeconds,
                phase.RoomElapsedSeconds,
                phase.TotalSeconds),
            participants);
    }
}
