using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Perfil de una amistad: parámetros de navegación, vitrina, logros, perfil no disponible, caché y cambio de cuenta.</summary>
public sealed class FriendProfileViewModelTests
{
    private const string StaleText = "Mostrando los datos de las 10:00; pueden no estar actualizados.";
    private const string FirstSessionDetail = "Conseguido el 13 de noviembre de 2026";

    private static readonly Guid Ana = SharingVmData.Ana;
    private static readonly Guid Bea = SharingVmData.Bea;

    private readonly FakeSharingService _sharing = new();
    private readonly FakeApiCallerForViewModel _account = new() { CurrentAccountId = Ana };
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeTimeProvider _time = new(SharingVmData.Now);
    private readonly FriendProfileViewModel _vm;

    public FriendProfileViewModelTests()
    {
        _vm = Create(_navigation);
    }

    private FriendProfileViewModel Create(INavigationService navigation) =>
        new(_sharing, _account, _dialogs, navigation, _announcer, NullLogger<FriendProfileViewModel>.Instance, _time);

    /// <summary>Abre el perfil de Beatriz con la navegación real (parámetros de la ruta).</summary>
    private void Navigate(Guid accountId, string displayName)
    {
        _vm.ApplyQueryAttributes(FriendProfileViewModel.BuildParameters(accountId, displayName));
    }

    private static FriendProfile BeaProfile(string[]? showcase = null, params SharedPost[] achievements) =>
        SharingVmData.Profile(Bea, "Beatriz",
            (showcase ?? []).Select((id, i) => SharingVmData.SharedAchievement(Guid.NewGuid(), id)).ToList(),
            achievements);

    // ===================== Carga =====================

    [Fact]
    public async Task InitializeAsync_LoadsShowcaseAndAchievements()
    {
        Navigate(Bea, "Beatriz");
        var first = SharingVmData.SharedAchievement(SharingVmData.PostBea, "first-session");
        var ten = SharingVmData.SharedAchievement(SharingVmData.PostBeaTen, "sessions-10");
        _sharing.ProfileResults.Enqueue(SharingVmData.Ok(BeaProfile(["first-session"], first, ten)));

        await _vm.InitializeAsync();

        Assert.True(_vm.ShowContent);
        Assert.False(_vm.HasError);
        Assert.False(_vm.NoShowcase);
        Assert.Equal(Bea, Assert.Single(_sharing.ProfileCalls));
        Assert.Equal("Beatriz", _vm.DisplayName);
        var shown = Assert.Single(_vm.Showcase);
        Assert.Equal("Primer paso", shown.Name);
        Assert.Equal(FirstSessionDetail, shown.Detail);
        Assert.Equal(2, _vm.Achievements.Count);
        Assert.False(_vm.HasStaleNotice);
    }

    [Fact]
    public async Task InitializeAsync_WeeklyGoalPosts_AreNotListed()
    {
        Navigate(Bea, "Beatriz");
        _sharing.ProfileResults.Enqueue(SharingVmData.Ok(SharingVmData.Profile(Bea, "Beatriz", [],
            [SharingVmData.SharedWeeklyGoal(Guid.NewGuid(), 90), SharingVmData.SharedAchievement(SharingVmData.PostBea, "first-session")])));

        await _vm.InitializeAsync();

        var entry = Assert.Single(_vm.Achievements);
        Assert.Equal("Primer paso", entry.Name);
    }

    // ===================== Perfil no disponible =====================

    [Fact]
    public async Task InitializeAsync_NotFound_ShowsNoLongerAvailableAndGoesBack()
    {
        Navigate(Bea, "Beatriz");
        _sharing.ProfileResults.Enqueue(SharingVmData.Fail<FriendProfile>(SharingResultStatus.NotFound));

        await _vm.InitializeAsync();

        var alert = Assert.Single(_dialogs.Alerts);
        Assert.Equal(FriendProfileViewModel.NotFoundTitle, alert.Title);
        Assert.Equal("..", Assert.Single(_navigation.Navigations).Route);
        Assert.False(_vm.ShowContent);
        Assert.Empty(_vm.Achievements);
    }

    // ===================== Caché =====================

    [Fact]
    public async Task InitializeAsync_FailureWithCache_ShowsStaleProfileWithNotice()
    {
        Navigate(Bea, "Beatriz");
        var cached = BeaProfile(["first-session"], SharingVmData.SharedAchievement(SharingVmData.PostBea, "first-session")) with
        {
            IsFromCache = true
        };
        _sharing.ProfileResults.Enqueue(SharingVmData.Fail(SharingResultStatus.ServerUnavailable, cached));

        await _vm.InitializeAsync();

        Assert.True(_vm.ShowContent);
        Assert.Single(_vm.Achievements);
        Assert.Single(_vm.Showcase);
        Assert.Equal(StaleText, _vm.StaleNotice);
        Assert.Equal(FriendsViewModel.ServerUnavailableMessage, _vm.ErrorMessage);
        Assert.False(_vm.ShowUnknown);
    }
}
