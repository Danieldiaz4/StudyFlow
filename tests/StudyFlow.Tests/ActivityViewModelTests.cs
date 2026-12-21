using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Pantalla «Actividad»: carga, paginación, refresco, reacciones, retirar y cambios de cuenta o de actividad.</summary>
public sealed class ActivityViewModelTests
{
    private const string StaleText = "Mostrando los datos de las 10:00; pueden no estar actualizados.";

    private static readonly Guid Ana = SharingVmData.Ana;
    private static readonly Guid Bea = SharingVmData.Bea;
    private static readonly Guid Carla = SharingVmData.Carla;

    private readonly FakeSharingService _sharing = new();
    private readonly FakeApiCallerForViewModel _account = new() { CurrentAccountId = Ana };
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();
    private readonly FakeTimeProvider _time = new(SharingVmData.Now);
    private readonly ActivityViewModel _vm;

    public ActivityViewModelTests()
    {
        _vm = new ActivityViewModel(_sharing, _account, _dialogs, _navigation, _announcer,
            NullLogger<ActivityViewModel>.Instance, _time);
    }

    private static ActivityItem FromBea(Guid postId, ReactionSummary? reactions = null) =>
        SharingVmData.Achievement(postId, "first-session", Bea, "Beatriz", reactions: reactions);

    private static ActivityItem Own(Guid postId) =>
        SharingVmData.Achievement(postId, "first-session", Ana, "Ana", isOwn: true);

    private static ActivityEntry Entry(ActivityViewModel vm, int index) => vm.Items[index];

    /// <summary>Carga la primera página con los elementos dados y deja la pantalla abierta.</summary>
    private Task OpenWithAsync(string? nextCursor, params ActivityItem[] items)
    {
        _sharing.FeedResults.Enqueue(SharingVmData.Ok(SharingVmData.Page(nextCursor, items)));
        return _vm.InitializeAsync();
    }

    // ===================== Carga inicial =====================

    [Fact]
    public async Task InitializeAsync_WithItems_ShowsFeedWithoutError()
    {
        await OpenWithAsync(null, FromBea(SharingVmData.PostBea), Own(SharingVmData.PostAna));

        Assert.Equal(2, _vm.Items.Count);
        Assert.True(_vm.ShowContent);
        Assert.False(_vm.IsEmpty);
        Assert.False(_vm.HasError);
        Assert.False(_vm.RequiresSignIn);
        Assert.False(_vm.HasMore);
        Assert.False(_vm.HasStaleNotice);
        Assert.Equal([(object?)null], _sharing.FeedCursors);
    }

    [Fact]
    public async Task InitializeAsync_FailureWithCache_ShowsCachedItemsWithStaleNotice()
    {
        var page = new ActivityPage([FromBea(SharingVmData.PostBea)], null, SharingVmData.Now) { IsFromCache = true };
        _sharing.FeedResults.Enqueue(SharingVmData.Fail(SharingResultStatus.ServerUnavailable, page));

        await _vm.InitializeAsync();

        Assert.Single(_vm.Items);
        Assert.Equal(StaleText, _vm.StaleNotice);
        Assert.True(_vm.HasStaleNotice);
        Assert.Equal(FriendsViewModel.ServerUnavailableMessage, _vm.ErrorMessage);
        Assert.False(_vm.ShowUnknown);
        Assert.Contains(FriendsViewModel.ServerUnavailableMessage, _announcer.Messages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializeAsync_WeeklyGoal_BuildsStoryAfterNameInHoursWithAuthorSeed(bool isOwn)
    {
        var author = isOwn ? Ana : Bea;
        await OpenWithAsync(null, SharingVmData.WeeklyGoal(SharingVmData.PostBea, author, "Beatriz", 360, isOwn));

        var entry = Entry(_vm, 0);
        var template = isOwn ? AppResources.Activity_StoryOwnWeeklyGoal : AppResources.Activity_StoryFriendWeeklyGoal;
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, template, StudyStatsService.FormatDuration(360)), entry.StoryAction);
        Assert.Equal(AvatarView.SeedFor(author), entry.AvatarSeed);
        Assert.StartsWith($"{entry.AuthorName} {entry.StoryAction}.", entry.Description);
    }

    [Fact]
    public async Task ReactCommand_ShowingCachedFeed_IsDisabledAndDoesNotCallServer()
    {
        var page = new ActivityPage([FromBea(SharingVmData.PostBea)], null, SharingVmData.Now) { IsFromCache = true };
        _sharing.FeedResults.Enqueue(SharingVmData.Fail(SharingResultStatus.NoNetwork, page));
        await _vm.InitializeAsync();
        var entry = Entry(_vm, 0);

        await entry.ReactCommand.ExecuteAsync(entry.Applause);

        Assert.False(_vm.CanUseNetwork);
        Assert.Empty(_sharing.ReactCalls);
        Assert.Empty(_dialogs.Alerts);
    }

    // ===================== Paginación =====================

    [Fact]
    public async Task LoadMoreCommand_AppendsNextPageWithoutDuplicates()
    {
        var first = FromBea(SharingVmData.PostBea);
        var second = Own(SharingVmData.PostAna);
        var third = SharingVmData.Achievement(SharingVmData.PostCarla, "days-7", Carla, "Carla");
        await OpenWithAsync("c1", first, second);
        var keptFirst = Entry(_vm, 0);
        // El servicio devuelve la lista acumulada (contrato de GetFeedAsync con cursor).
        _sharing.FeedResults.Enqueue(SharingVmData.Ok(SharingVmData.Page(null, first, second, third)));

        await _vm.LoadMoreCommand.ExecuteAsync();

        Assert.Equal(3, _vm.Items.Count);
        Assert.Equal([SharingVmData.PostBea, SharingVmData.PostAna, SharingVmData.PostCarla], _vm.Items.Select(i => i.PostId));
        Assert.Same(keptFirst, _vm.Items[0]);
        Assert.False(_vm.HasMore);
        Assert.Equal([(object?)null, "c1"], _sharing.FeedCursors);
    }

    [Fact]
    public async Task LoadMoreInvalidCursor_ReloadsFromTheBeginning()
    {
        await OpenWithAsync("c1", FromBea(SharingVmData.PostBea));
        _sharing.FeedResults.Enqueue(SharingVmData.Fail<ActivityPage>(SharingResultStatus.InvalidCursor));
        _sharing.FeedResults.Enqueue(SharingVmData.Ok(SharingVmData.Page(null, Own(SharingVmData.PostAna))));

        await _vm.LoadMoreCommand.ExecuteAsync();

        Assert.Equal([(object?)null, "c1", null], _sharing.FeedCursors);
        Assert.Equal([SharingVmData.PostAna], _vm.Items.Select(i => i.PostId));
        Assert.Contains(SharingMessages.InvalidCursorMessage, _announcer.Messages);
        Assert.False(_vm.HasLoadMoreError);
    }

    // ===================== Reacciones =====================

    [Fact]
    public async Task ReactCommand_SameReactionAgain_SendsNullToRemoveIt()
    {
        await OpenWithAsync(null, FromBea(SharingVmData.PostBea, new ReactionSummary(1, 0, 0, 0, ReactionType.Applause)));
        var entry = Entry(_vm, 0);
        Assert.True(entry.Applause.IsMine);
        _sharing.ReactResults.Enqueue(SharingVmData.Ok(ReactionSummary.Empty));

        await entry.ReactCommand.ExecuteAsync(entry.Applause);

        Assert.Equal([(SharingVmData.PostBea, (ReactionType?)null)], _sharing.ReactCalls);
        Assert.False(entry.Applause.IsMine);
        Assert.Equal(0, entry.Applause.Count);
        Assert.Equal("Has quitado tu reacción.", Assert.Single(_announcer.Messages));
    }

    [Fact]
    public async Task ReactCommand_DoubleTap_SendsOnlyOneReactionAtATime()
    {
        await OpenWithAsync(null, FromBea(SharingVmData.PostBea));
        var entry = Entry(_vm, 0);
        _sharing.ReactGate = new TaskCompletionSource<SharingResult<ReactionSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = entry.ReactCommand.ExecuteAsync(entry.Applause);
        var second = entry.ReactCommand.ExecuteAsync(entry.Cheer);
        await second;
        Assert.Single(_sharing.ReactCalls);

        _sharing.ReactGate.SetResult(SharingVmData.Ok(new ReactionSummary(1, 0, 0, 0, ReactionType.Applause)));
        await first;

        Assert.Single(_sharing.ReactCalls);
        Assert.Equal(1, entry.Applause.Count);
    }

    [Fact]
    public async Task ReactCommand_AccountChanged_ClearsAndReloadsForCurrentAccount()
    {
        await OpenWithAsync(null, FromBea(SharingVmData.PostBea));
        var entry = Entry(_vm, 0);
        _account.CurrentAccountId = Carla;
        _sharing.ReactResults.Enqueue(SharingVmData.Fail<ReactionSummary>(SharingResultStatus.AccountChanged));
        _sharing.FeedResults.Enqueue(SharingVmData.Ok(SharingVmData.Page(null,
            SharingVmData.Achievement(SharingVmData.PostCarla, "days-7", Carla, "Carla"))));

        await entry.ReactCommand.ExecuteAsync(entry.Applause);
        await _vm.WhenEventHandledAsync();

        Assert.Equal([SharingVmData.PostCarla], _vm.Items.Select(i => i.PostId));
        Assert.Equal(2, _sharing.FeedCursors.Count);
        Assert.Empty(_dialogs.Alerts);
        Assert.False(_vm.RequiresSignIn);
    }

    // ===================== Eventos y retirar =====================

    [Fact]
    public async Task Suspend_DuringLoad_DiscardsTheResult()
    {
        _sharing.FeedGate = new TaskCompletionSource<SharingResult<ActivityPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var init = _vm.InitializeAsync();

        _vm.Suspend();
        _sharing.FeedGate.SetResult(SharingVmData.Ok(SharingVmData.Page(null, FromBea(SharingVmData.PostBea))));
        await init;

        Assert.Empty(_vm.Items);
        Assert.False(_vm.ShowContent);
        Assert.False(_vm.HasError);
    }

    [Fact]
    public async Task RetractAsync_ReloadDuringRetract_RemovesCardByPostId()
    {
        await OpenWithAsync(null, Own(SharingVmData.PostAna), FromBea(SharingVmData.PostBea));
        var entry = Entry(_vm, 0);
        _sharing.RetractPostResults.Enqueue(SharingResult.Ok());
        // La recarga provocada por ActivityChanged llega antes de que RetractPostAsync devuelva el éxito. El servidor aún
        // devuelve la publicación, pero con otra fecha: la tarjeta se recrea y ya no es la instancia de «entry».
        _sharing.FeedResults.Enqueue(SharingVmData.Ok(SharingVmData.Page(null,
            SharingVmData.Achievement(SharingVmData.PostAna, "first-session", Ana, "Ana", isOwn: true, minutesAgo: 1),
            FromBea(SharingVmData.PostBea))));
        _sharing.RetractPostHook = _sharing.RaiseActivityChanged;
        _dialogs.ConfirmResult = true;

        await entry.RetractCommand.ExecuteAsync();
        await _vm.WhenEventHandledAsync();

        Assert.Equal(2, _sharing.FeedCursors.Count);
        Assert.DoesNotContain(SharingVmData.PostAna, _vm.Items.Select(i => i.PostId));
        Assert.Equal([SharingVmData.PostBea], _vm.Items.Select(i => i.PostId));
        Assert.Equal(ActivityViewModel.RetractedAnnouncement, Assert.Single(_announcer.Messages));
    }
}
