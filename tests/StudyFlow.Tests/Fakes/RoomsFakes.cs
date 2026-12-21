using StudyFlow.Models;
using StudyFlow.Services;

namespace StudyFlow.Tests.Fakes;

/// <summary>Datos de salas para los tests de ViewModels.</summary>
public static class RoomsFakeData
{
    public static readonly DateTime Origin = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
    public static readonly Guid RoomId = Guid.Parse("5a000000-0000-0000-0000-000000000001");

    public static RoomState SampleRoom() => State();

    /// <summary>Sala con valores por defecto (en marcha, organizadora Ana, plan 25/5/2) salvo lo indicado.</summary>
    public static RoomState State(
        RoomStatus status = RoomStatus.Running, bool isOrganizer = true, RoomEndReason? endReason = null, DateTime? endedAt = null,
        IReadOnlyList<RoomParticipant>? participants = null, IReadOnlyList<RoomInterval>? runs = null, string? goalId = null)
    {
        var people = participants ?? [new RoomParticipant(FakeApiHandler.AnaId, "Ana", true, true, RoomPresence.Studying, Origin)];
        var timeline = runs ?? (status is RoomStatus.Lobby ? [] : [new RoomInterval(Origin, endedAt)]);
        return new RoomState(
            RoomId, status, endReason, new RoomPlan(25, 5, 2), Origin.AddMinutes(-5),
            status is RoomStatus.Lobby ? null : Origin, endedAt, Origin.AddHours(24), isOrganizer ? "K7P2M9QX" : null, isOrganizer,
            timeline, people)
        {
            GoalId = goalId
        };
    }

    public static RoomsResult<RoomState> Ok() => RoomsResult<RoomState>.Ok(SampleRoom(), null);

    public static RoomsResult<RoomState> Ok(RoomState state) => RoomsResult<RoomState>.Ok(state, null);

    public static RoomsResult<RoomState> Failure(RoomsResultStatus status) =>
        RoomsResult<RoomState>.From(RoomsResult.Failure(status));
}

/// <summary>
/// Servicio de salas a mano. Cada acción cuenta sus llamadas y devuelve <see cref="Default"/> (o la cola de
/// <see cref="RefreshResults"/> para las consultas). <see cref="CurrentRoom"/> y <see cref="CurrentPhase"/> se fijan en el test.
/// </summary>
public sealed class FakeRoomsService : IRoomsService
{
    private EventHandler? _stateChanged;

    public Queue<RoomsResult<RoomState>> RefreshResults { get; } = new();
    public RoomsResult<RoomState> Default { get; set; } = RoomsFakeData.Ok();
    public RoomsResult<RoomState?> CurrentResult { get; set; } = RoomsResult<RoomState?>.Ok(null, null);
    public RoomState? CurrentRoom { get; set; }
    public RoomPhase CurrentPhase { get; set; }
    public TimeSpan StudiedTime { get; set; }
    public bool IsConnectionLost { get; set; }
    public RoomFinishSummary? Finished { get; set; }
    public int RefreshCalls { get; private set; }
    public int CreateCalls { get; private set; }
    public int JoinCalls { get; private set; }
    public int StartCalls { get; private set; }
    public int PauseCalls { get; private set; }
    public int ResumeCalls { get; private set; }
    public int EndCalls { get; private set; }
    public int LeaveCalls { get; private set; }
    public int LeaveLocallyCalls { get; private set; }
    public int RegenerateCalls { get; private set; }
    public int RemoveCalls { get; private set; }
    public int GetCurrentCalls { get; private set; }
    public RoomsResultStatus LeaveStatus { get; set; } = RoomsResultStatus.Success;
    public int Subscribers => _stateChanged?.GetInvocationList().Length ?? 0;

    public RoomState? Current => CurrentRoom;
    public bool HasActiveRoom { get; set; }
    public TimeSpan ClockOffset => TimeSpan.Zero;
    public TimeSpan MyStudiedTime => StudiedTime;
    public RoomFinishSummary? LastFinished => Finished;

    public event EventHandler? StateChanged
    {
        add => _stateChanged += value;
        remove => _stateChanged -= value;
    }

    /// <summary>Dispara <see cref="StateChanged"/> como lo haría el servicio real.</summary>
    public void RaiseStateChanged() => _stateChanged?.Invoke(this, EventArgs.Empty);

    public Task<RoomsResult<RoomState>> RefreshAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        RefreshCalls++;
        return Task.FromResult(RefreshResults.Count > 0 ? RefreshResults.Dequeue() : Default);
    }

    public Task<RoomsResult<RoomState>> CreateRoomAsync(RoomPlan plan, string goalId, CancellationToken cancellationToken = default)
    {
        CreateCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> JoinAsync(string code, string goalId, CancellationToken cancellationToken = default)
    {
        JoinCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState?>> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        GetCurrentCalls++;
        return Task.FromResult(CurrentResult);
    }

    public Task<RoomsResult<RoomState>> StartAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        StartCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> PauseAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        PauseCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> ResumeAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        ResumeCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> EndAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        EndCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> LeaveAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        LeaveCalls++;
        return Task.FromResult(LeaveStatus == RoomsResultStatus.Success ? Default : RoomsResult<RoomState>.From(RoomsResult.Failure(LeaveStatus)));
    }

    public Task<RoomsResult> LeaveLocallyAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        LeaveLocallyCalls++;
        return Task.FromResult(new RoomsResult { Status = RoomsResultStatus.Success });
    }

    public Task<RoomsResult<RoomState>> RegenerateCodeAsync(Guid roomId, CancellationToken cancellationToken = default)
    {
        RegenerateCalls++;
        return Task.FromResult(Default);
    }

    public Task<RoomsResult<RoomState>> RemoveParticipantAsync(Guid roomId, Guid accountId, CancellationToken cancellationToken = default)
    {
        RemoveCalls++;
        return Task.FromResult(Default);
    }

    public Task RecoverAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void ClearLastFinished() => Finished = null;
}
