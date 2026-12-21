using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Privacidad: interruptores de compartir automático (logros y metas semanales) y su reversión si no se guardan.</summary>
public sealed class PrivacyViewModelAutoShareTests
{
    private static readonly Guid Ana = FriendsVmData.AnaId;

    private readonly FriendsClock _clock = new(FriendsVmData.Now);
    private readonly FakeFriendsService _friends = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeApiCallerForViewModel _account = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly PrivacyViewModel _vm;

    public PrivacyViewModelAutoShareTests()
    {
        _account.CurrentAccountId = Ana;
        _vm = new PrivacyViewModel(_friends, _accounts, _account, _dialogs, _navigation, _announcer,
            NullLogger<PrivacyViewModel>.Instance, _clock);
    }

    /// <summary>Abre la pantalla con el ajuste guardado dado (sin bloqueados).</summary>
    private Task LoadAsync(bool achievements, bool weeklyGoals)
    {
        _friends.PrivacyResults.Enqueue(FriendsVmData.Ok(new PrivacySettings(true, achievements, weeklyGoals)));
        _friends.BlockedListResults.Enqueue(FriendsVmData.Ok<IReadOnlyList<BlockedAccountItem>>([]));
        return _vm.InitializeAsync();
    }

    private static FriendsResult<PrivacySettings> Saved(bool achievements, bool weeklyGoals) =>
        FriendsVmData.Ok(new PrivacySettings(true, achievements, weeklyGoals));

    // ===================== Valores iniciales =====================

    [Fact]
    public async Task InitializeAsync_ReadsAutoShareFromPrivacySettings()
    {
        await LoadAsync(achievements: true, weeklyGoals: false);

        Assert.True(_vm.AutoShareAchievements);
        Assert.False(_vm.AutoShareWeeklyGoals);
        Assert.Empty(_friends.SetAutoShareCalls);
        Assert.False(_vm.HasPrivacyNotice);
    }

    // ===================== Interruptores =====================

    [Fact]
    public async Task AutoShareAchievements_On_SavesOnlyThatSettingAndShowsNotice()
    {
        await LoadAsync(achievements: false, weeklyGoals: false);
        _friends.SetAutoShareResults.Enqueue(Saved(achievements: true, weeklyGoals: false));

        _vm.AutoShareAchievements = true;
        await _vm.WhenToggleHandledAsync();

        Assert.Equal([(true, (bool?)null)], _friends.SetAutoShareCalls);
        Assert.True(_vm.AutoShareAchievements);
        Assert.Equal(PrivacyViewModel.AutoShareAchievementsOnNotice, _vm.PrivacyNotice);
        Assert.Equal(PrivacyViewModel.AutoShareAchievementsOnNotice, Assert.Single(_announcer.Messages));
        Assert.False(_vm.HasPrivacyError);
    }

    // ===================== Fallo: vuelve al valor confirmado =====================

    [Fact]
    public async Task AutoShareAchievements_SaveFails_RevertsToConfirmedValue()
    {
        await LoadAsync(achievements: false, weeklyGoals: false);
        _friends.SetAutoShareResults.Enqueue(FriendsVmData.Fail<PrivacySettings>(FriendsResultStatus.ServerUnavailable));

        _vm.AutoShareAchievements = true;
        await _vm.WhenToggleHandledAsync();

        Assert.False(_vm.AutoShareAchievements);
        Assert.True(_vm.HasPrivacyError);
        Assert.False(_vm.HasPrivacyNotice);
        Assert.Null(_vm.PrivacyNotice);
    }

    [Fact]
    public async Task AutoShareAchievements_NotLoaded_DoesNotSaveAndReverts()
    {
        // Sin el ajuste confirmado no se guarda nada: el interruptor no puede quedarse en un valor no guardado.
        _vm.AutoShareAchievements = true;
        await _vm.WhenToggleHandledAsync();

        Assert.Empty(_friends.SetAutoShareCalls);
        Assert.False(_vm.AutoShareAchievements);
    }
}
