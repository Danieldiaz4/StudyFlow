using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests.Fakes;

/// <summary>Datos comunes de las pruebas de amistades. Zona fija UTC+1 para que las fechas no dependan de la máquina.</summary>
public static class FriendsVmData
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("StudyFlow-Test", TimeSpan.FromHours(1), "UTC+1", "UTC+1");

    /// <summary>Viernes 13 de noviembre de 2026, 10:00 UTC (11:00 en la zona de prueba).</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Domingo 22 de noviembre de 2026, 18:30 en la zona de prueba.</summary>
    public static readonly DateTimeOffset Expiry = new(2026, 11, 22, 17, 30, 0, TimeSpan.Zero);

    public static readonly Guid AnaId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid BeaId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public static readonly Guid CarlaId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    public static FriendRequestItem Request(string name, Guid? id = null, DateTimeOffset? createdAtUtc = null) =>
        new(id ?? Guid.NewGuid(), Guid.NewGuid(), name, createdAtUtc ?? Now.AddDays(-2));

    public static FriendItem Friend(string name, Guid? accountId = null) =>
        new(accountId ?? Guid.NewGuid(), name, Now.AddDays(-30));

    public static FriendsSummary Summary(IReadOnlyList<FriendItem>? friends = null,
        IReadOnlyList<FriendRequestItem>? incoming = null, IReadOnlyList<FriendRequestItem>? outgoing = null,
        DateTimeOffset? retrievedAtUtc = null, bool fromCache = false) =>
        new(friends ?? [], incoming ?? [], outgoing ?? [], retrievedAtUtc ?? Now) { IsFromCache = fromCache };

    public static InvitationState Active(string? code = "ABCDEFGH", DateTimeOffset? expiresAtUtc = null) =>
        new(true, expiresAtUtc ?? Expiry, code);

    public static FriendsResult<T> Ok<T>(T value) => FriendsResult<T>.Ok(value);

    public static FriendsResult<T> Fail<T>(FriendsResultStatus status, T? lastKnown = default) =>
        FriendsResult<T>.From(FriendsResult.Failure(status), lastKnown);
}

/// <summary>Reloj con zona fija para <see cref="FriendsViewModel"/>; el instante se puede adelantar.</summary>
public sealed class FriendsClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => FriendsVmData.Zone;

    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

/// <summary>
/// Sustituye a <see cref="IFriendsService"/>. Cada método consume la siguiente respuesta preparada de su cola (si no hay,
/// falla la prueba). Los <c>...Gate</c> hacen esperar la <b>siguiente</b> llamada hasta que el test completa la tarea;
/// ignoran el token, así que la respuesta llega aunque la operación se haya cancelado.
/// </summary>
public sealed class FakeFriendsService : IFriendsService
{
    public Queue<FriendsResult<FriendsSummary>> SummaryResults { get; } = new();
    public List<bool> SummaryCalls { get; } = [];
    /// <summary>Se invoca al entrar en <see cref="GetSummaryAsync"/> con el valor de <c>forceRefresh</c>.</summary>
    public Action<bool>? OnSummaryCall { get; set; }
    public TaskCompletionSource? SummaryGate { get; set; }

    public Queue<FriendsResult<InvitationState>> InvitationResults { get; } = new();
    public int InvitationCalls { get; private set; }
    public TaskCompletionSource? InvitationGate { get; set; }

    public Queue<FriendsResult<InvitationState>> CreateResults { get; } = new();
    public int CreateCalls { get; private set; }
    public TaskCompletionSource? CreateGate { get; set; }

    public Queue<FriendsResult> RevokeResults { get; } = new();
    public int RevokeCalls { get; private set; }

    public List<string> SendCodes { get; } = [];
    public Queue<FriendsResult<FriendRequestItem>> SendResults { get; } = new();

    public Queue<FriendsResult<FriendItem>> AcceptResults { get; } = new();
    public Queue<FriendsResult> RejectResults { get; } = new();
    public Queue<FriendsResult> CancelResults { get; } = new();
    public Queue<FriendsResult> RemoveResults { get; } = new();

    public List<Guid> Accepted { get; } = [];
    public List<Guid> Rejected { get; } = [];
    public List<Guid> Cancelled { get; } = [];
    public List<Guid> Removed { get; } = [];

    public async Task<FriendsResult<FriendsSummary>> GetSummaryAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        SummaryCalls.Add(forceRefresh);
        OnSummaryCall?.Invoke(forceRefresh);
        var gate = SummaryGate;
        SummaryGate = null;
        if (gate is not null) await gate.Task;
        return Next(SummaryResults, nameof(GetSummaryAsync));
    }

    public async Task<FriendsResult<InvitationState>> GetInvitationAsync(CancellationToken cancellationToken = default)
    {
        InvitationCalls++;
        var gate = InvitationGate;
        InvitationGate = null;
        if (gate is not null) await gate.Task;
        return Next(InvitationResults, nameof(GetInvitationAsync));
    }

    public async Task<FriendsResult<InvitationState>> CreateInvitationAsync(CancellationToken cancellationToken = default)
    {
        CreateCalls++;
        var gate = CreateGate;
        CreateGate = null;
        if (gate is not null) await gate.Task;
        return Next(CreateResults, nameof(CreateInvitationAsync));
    }

    public Task<FriendsResult> RevokeInvitationAsync(CancellationToken cancellationToken = default)
    {
        RevokeCalls++;
        return Task.FromResult(Next(RevokeResults, nameof(RevokeInvitationAsync)));
    }

    public Task<FriendsResult<FriendRequestItem>> SendFriendRequestAsync(string code, CancellationToken cancellationToken = default)
    {
        SendCodes.Add(code);
        return Task.FromResult(Next(SendResults, nameof(SendFriendRequestAsync)));
    }

    public Task<FriendsResult<FriendItem>> AcceptFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        Accepted.Add(requestId);
        return Task.FromResult(Next(AcceptResults, nameof(AcceptFriendRequestAsync)));
    }

    public Task<FriendsResult> RejectFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        Rejected.Add(requestId);
        return Task.FromResult(Next(RejectResults, nameof(RejectFriendRequestAsync)));
    }

    public Task<FriendsResult> CancelFriendRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        Cancelled.Add(requestId);
        return Task.FromResult(Next(CancelResults, nameof(CancelFriendRequestAsync)));
    }

    public Task<FriendsResult> RemoveFriendAsync(Guid friendAccountId, CancellationToken cancellationToken = default)
    {
        Removed.Add(friendAccountId);
        return Task.FromResult(Next(RemoveResults, nameof(RemoveFriendAsync)));
    }

    // Tramo C: bloqueos, reportes y privacidad. Cada método consume su cola; BlockGate retiene BlockAsync.
    public Queue<FriendsResult<IReadOnlyList<BlockedAccountItem>>> BlockedListResults { get; } = new();
    public int BlockedListCalls { get; private set; }

    public Queue<FriendsResult<BlockedAccountItem>> BlockResults { get; } = new();
    public List<Guid> Blocks { get; } = [];
    /// <summary>Si no es null, <see cref="BlockAsync"/> espera a esta tarea antes de responder (ignora el token).</summary>
    public TaskCompletionSource? BlockGate { get; set; }
    /// <summary>Se completa al entrar en <see cref="BlockAsync"/>.</summary>
    public TaskCompletionSource BlockStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Queue<FriendsResult> UnblockResults { get; } = new();
    public List<Guid> Unblocks { get; } = [];

    public Queue<FriendsResult> ReportResults { get; } = new();
    public List<(Guid AccountId, ReportReason Reason, string? Comment)> Reports { get; } = [];

    public Queue<FriendsResult<PrivacySettings>> PrivacyResults { get; } = new();
    public int PrivacyCalls { get; private set; }

    public Queue<FriendsResult<PrivacySettings>> SetPrivacyResults { get; } = new();
    public List<bool> SetPrivacyCalls { get; } = [];

    public Task<FriendsResult<IReadOnlyList<BlockedAccountItem>>> GetBlockedAsync(CancellationToken cancellationToken = default)
    {
        BlockedListCalls++;
        return Task.FromResult(Next(BlockedListResults, nameof(GetBlockedAsync)));
    }

    public async Task<FriendsResult<BlockedAccountItem>> BlockAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        Blocks.Add(accountId);
        BlockStarted.TrySetResult();
        var gate = BlockGate;
        BlockGate = null;
        if (gate is not null) await gate.Task;
        return Next(BlockResults, nameof(BlockAsync));
    }

    public Task<FriendsResult> UnblockAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        Unblocks.Add(accountId);
        return Task.FromResult(Next(UnblockResults, nameof(UnblockAsync)));
    }

    public Task<FriendsResult> ReportAsync(Guid accountId, ReportReason reason, string? comment,
        CancellationToken cancellationToken = default)
    {
        Reports.Add((accountId, reason, comment));
        return Task.FromResult(Next(ReportResults, nameof(ReportAsync)));
    }

    public Task<FriendsResult<PrivacySettings>> GetPrivacyAsync(CancellationToken cancellationToken = default)
    {
        PrivacyCalls++;
        return Task.FromResult(Next(PrivacyResults, nameof(GetPrivacyAsync)));
    }

    public Task<FriendsResult<PrivacySettings>> SetAcceptsFriendRequestsAsync(bool acceptsFriendRequests,
        CancellationToken cancellationToken = default)
    {
        SetPrivacyCalls.Add(acceptsFriendRequests);
        return Task.FromResult(Next(SetPrivacyResults, nameof(SetAcceptsFriendRequestsAsync)));
    }

    // Etapa 3: compartir automático y avisos para SharingService.
    public Queue<FriendsResult<PrivacySettings>> SetAutoShareResults { get; } = new();
    public List<(bool? Achievements, bool? WeeklyGoals)> SetAutoShareCalls { get; } = [];

    public event EventHandler<FriendRelationshipEndedEventArgs>? RelationshipEnded;
    public event EventHandler<PrivacySettingsChangedEventArgs>? PrivacyChanged;

    public Task<FriendsResult<PrivacySettings>> SetAutoShareAsync(bool? autoShareAchievements, bool? autoShareWeeklyGoals,
        CancellationToken cancellationToken = default)
    {
        SetAutoShareCalls.Add((autoShareAchievements, autoShareWeeklyGoals));
        return Task.FromResult(Next(SetAutoShareResults, nameof(SetAutoShareAsync)));
    }

    public void RaiseRelationshipEnded(Guid owner, Guid accountId, bool blocked) =>
        RelationshipEnded?.Invoke(this, new FriendRelationshipEndedEventArgs(owner, accountId, blocked));

    public void RaisePrivacyChanged(Guid accountId, PrivacySettings settings) =>
        PrivacyChanged?.Invoke(this, new PrivacySettingsChangedEventArgs(accountId, settings));

    private static T Next<T>(Queue<T> queue, string call) =>
        queue.Count > 0 ? queue.Dequeue() : throw new InvalidOperationException($"No hay respuesta preparada para {call}.");
}

/// <summary>
/// Conjunto de fakes y el <see cref="FriendsViewModel"/> ya construido. Empieza con sesión de Ana y el reloj en
/// <see cref="FriendsVmData.Now"/>.
/// </summary>
public sealed class FriendsHarness
{
    public FriendsClock Clock { get; }
    public FakeFriendsService Friends { get; } = new();
    public FakeApiCallerForViewModel Account { get; } = new();
    public FakeDialogService Dialogs { get; } = new();
    public FakeNavigationService Navigation { get; } = new();
    public FakeTextShare Share { get; } = new();
    public FakeClipboard Clipboard { get; } = new();
    public FakeAccessibilityAnnouncer Announcer { get; } = new();
    public FriendsViewModel ViewModel { get; }

    public FriendsHarness(DateTimeOffset? now = null)
    {
        Clock = new FriendsClock(now ?? FriendsVmData.Now);
        ViewModel = new FriendsViewModel(Friends, Account, Dialogs, Navigation, Share, Clipboard, Announcer,
            NullLogger<FriendsViewModel>.Instance, Clock);
        Account.CurrentAccountId = FriendsVmData.AnaId;
    }

    /// <summary>Prepara una carga sin caché (lista y código) y abre la pantalla.</summary>
    public Task LoadAsync(FriendsSummary summary, InvitationState? invitation = null)
    {
        Friends.SummaryResults.Enqueue(FriendsVmData.Ok(summary));
        Friends.InvitationResults.Enqueue(FriendsVmData.Ok(invitation ?? InvitationState.Inactive));
        return ViewModel.InitializeAsync();
    }

    /// <summary>Nombres de todas las filas, en orden de la lista.</summary>
    public List<string> Names() => ViewModel.Groups.SelectMany(g => g).Select(e => e.DisplayName).ToList();
}
