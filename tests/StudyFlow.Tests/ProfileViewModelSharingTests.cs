using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Mi perfil con compartir logros (etapa 3): estados por logro, compartir, retirar, vitrina y avisos.</summary>
public sealed class ProfileViewModelSharingTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = SharingVmData.Now;
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeSharingService _sharing = new();
    private readonly AchievementService _service;
    private readonly ProfileViewModel _vm;

    public ProfileViewModelSharingTests()
    {
        _service = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        _vm = Create(_sharing);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private ProfileViewModel Create(ISharingService? sharing) =>
        new(_service, _dialogs, _accounts, _navigation, NullLogger<ProfileViewModel>.Instance, _time, sharing);

    /// <summary>Con sesión de Ana en este dispositivo.</summary>
    private void SignIn() => _accounts.Current = new AccountInfo(Guid.NewGuid(), "ana@studyflow.test", "Ana");

    // 11 sesiones de 1 min en días seguidos: desbloquea primer paso, diez pasos, 7 días y racha de 3.
    private async Task SeedUnlocksAsync()
    {
        for (var i = 1; i <= 11; i++)
            await _database.Db.SaveSessionAsync(new StudySession
            {
                GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-i), DurationSeconds = 60
            });
        _database.ExecuteRaw("UPDATE AchievementEvaluationState SET CatalogVersion = 0 WHERE Id = 1");
    }

    private AchievementItem Item(string id) => Assert.Single(_vm.Items, i => i.Id == id);

    /// <summary>Estado de compartir confirmado por el servidor para los logros dados.</summary>
    private static SharingResult<MySharingState> Known(params (string Id, AchievementShareState State)[] entries) =>
        SharingVmData.Ok(SharingVmData.State(true, entries));

    // ===================== Sin servicio o sin sesión =====================

    [Fact]
    public async Task InitializeAsync_SignedOut_HidesSharingWithoutQueryingState()
    {
        await SeedUnlocksAsync();

        await _vm.InitializeAsync();

        Assert.False(_vm.ShowSocial);
        Assert.All(_vm.Items, i => Assert.False(i.ShowSharing));
        Assert.Equal(0, _sharing.SharingStateCalls);
    }

    // ===================== Estados por logro =====================

    [Fact]
    public async Task InitializeAsync_SignedIn_ShowsStatePerUnlockedAchievement()
    {
        await SeedUnlocksAsync();
        SignIn();
        _sharing.SharingStateResults.Enqueue(Known(
            ("first-session", AchievementShareState.Shared),
            ("sessions-10", AchievementShareState.Pending)));

        await _vm.InitializeAsync();

        Assert.True(_vm.ShowSocial);
        Assert.False(_vm.HasSharingNotice);

        var shared = Item("first-session");
        Assert.Equal(AchievementShareState.Shared, shared.ShareState);
        Assert.False(shared.CanShare);
        Assert.True(shared.CanRetract);
        Assert.Equal("Compartido con tus amigos", shared.ShareStatus);

        var pending = Item("sessions-10");
        Assert.Equal(AchievementShareState.Pending, pending.ShareState);
        Assert.False(pending.CanShare);
        Assert.True(pending.CanRetract);
        Assert.Equal("Pendiente de enviar", pending.ShareStatus);

        var notShared = Item("days-7");
        Assert.True(notShared.IsUnlocked);
        Assert.Equal(AchievementShareState.NotShared, notShared.ShareState);
        Assert.True(notShared.CanShare);
        Assert.False(notShared.CanRetract);
        Assert.Equal("Sin compartir", notShared.ShareStatus);
        Assert.Equal("Siete días de estudio: sin compartir", notShared.ShareStatusDescription);
    }

    // ===================== Compartir =====================

    [Fact]
    public async Task ShareCommand_Success_QueuesAndShowsPending()
    {
        await SeedUnlocksAsync();
        SignIn();
        _sharing.SharingStateResults.Enqueue(Known());
        _sharing.ShareResults.Enqueue(SharingResult.Ok());
        _sharing.SharingStateResults.Enqueue(Known(("days-7", AchievementShareState.Pending)));
        await _vm.InitializeAsync();

        await _vm.ShareCommand.ExecuteAsync(Item("days-7"));

        Assert.Equal(["days-7"], _sharing.ShareCalls);
        Assert.Equal(AchievementShareState.Pending, Item("days-7").ShareState);
        Assert.True(Item("days-7").CanRetract);
        Assert.False(_vm.HasError);
    }

    // ===================== Retirar =====================

    // ===================== Cambios de estado =====================

    [Fact]
    public async Task SharingStateChanged_RefreshesStates()
    {
        await SeedUnlocksAsync();
        SignIn();
        _sharing.SharingStateResults.Enqueue(Known());
        await _vm.InitializeAsync();
        Assert.Equal(AchievementShareState.NotShared, Item("days-7").ShareState);
        _sharing.SharingStateResults.Enqueue(Known(("days-7", AchievementShareState.Shared)));

        _sharing.RaiseSharingStateChanged();
        await _vm.WhenSharingStateHandledAsync();

        Assert.Equal(AchievementShareState.Shared, Item("days-7").ShareState);
    }

    // ===================== Vitrina =====================

    [Fact]
    public async Task FeaturedChange_SignedIn_PublishesShowcaseInBackground()
    {
        await SeedUnlocksAsync();
        SignIn();
        _sharing.SharingStateResults.Enqueue(Known(("first-session", AchievementShareState.Shared)));
        _sharing.PublishShowcaseResults.Enqueue(SharingVmData.Ok<IReadOnlyList<string>>(["first-session"]));
        await _vm.InitializeAsync();

        await _vm.AddFeaturedCommand.ExecuteAsync(Item("first-session"));
        await _vm.WhenShowcasePublishedAsync();

        Assert.Equal([new[] { "first-session" }], _sharing.ShowcaseCalls);
        Assert.Single(_vm.Featured);
        Assert.False(_vm.HasError);
    }

    // ===================== Navegación =====================
}
