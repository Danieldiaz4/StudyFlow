using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>
/// «Privacidad»: la cabecera y el pie de la lista son objetos que se sustituyen cuando cambia algo que altera su tamaño
/// (para que la CollectionView los vuelva a medir), pero no al escribir la contraseña del pie.
/// </summary>
public sealed class PrivacyViewModelListSectionsTests
{
    private readonly FakeFriendsService _friends = new();
    private readonly FakeApiCallerForViewModel _account = new() { CurrentAccountId = FriendsVmData.AnaId };
    private readonly PrivacyViewModel _vm;

    public PrivacyViewModelListSectionsTests()
    {
        _vm = new PrivacyViewModel(_friends, new FakeAccountService(), _account, new FakeDialogService(), new FakeNavigationService(),
            new FakeAccessibilityAnnouncer(), NullLogger<PrivacyViewModel>.Instance, new FriendsClock(FriendsVmData.Now));
    }

    private Task LoadAsync(params BlockedAccountItem[] blocked)
    {
        _friends.PrivacyResults.Enqueue(FriendsVmData.Ok(new PrivacySettings(true)));
        _friends.BlockedListResults.Enqueue(FriendsVmData.Ok<IReadOnlyList<BlockedAccountItem>>(blocked));
        return _vm.InitializeAsync();
    }

    /// <summary>Cuenta las sustituciones de la cabecera mientras dura la acción (también las intermedias).</summary>
    private async Task<int> CountHeaderChangesAsync(Func<Task> action)
    {
        var changes = 0;
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PrivacyViewModel.ListHeader)) changes++;
        }
        _vm.PropertyChanged += OnChanged;
        try { await action(); }
        finally { _vm.PropertyChanged -= OnChanged; }
        return changes;
    }

    private static BlockedAccountItem Blocked(Guid id, string name) => new(id, name, FriendsVmData.Now.AddDays(-3));

    [Fact]
    public async Task TypingPassword_DoesNotReplaceFooter()
    {
        await LoadAsync();
        var footer = _vm.ListFooter;
        var header = _vm.ListHeader;

        _vm.DeletePassword = "C";
        _vm.DeletePassword = "Cl";
        _vm.ConfirmIrreversible = true;

        Assert.Same(footer, _vm.ListFooter);
        Assert.Same(header, _vm.ListHeader);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToggleAcceptRequests_SuccessOrFailure_NeverReplacesHeader(bool succeeds)
    {
        await LoadAsync();
        var header = _vm.ListHeader;
        _friends.SetPrivacyResults.Enqueue(succeeds
            ? FriendsVmData.Ok(new PrivacySettings(false))
            : FriendsVmData.Fail<PrivacySettings>(FriendsResultStatus.ServerUnavailable));

        var changes = await CountHeaderChangesAsync(async () =>
        {
            _vm.AcceptsFriendRequests = false;
            await _vm.WhenToggleHandledAsync();
        });

        Assert.Equal(0, changes);
        Assert.Same(header, _vm.ListHeader);
        Assert.Single(_friends.SetPrivacyCalls);
    }

    [Fact]
    public async Task Unblock_LastOne_ReplacesHeaderOnceForEmptyState()
    {
        await LoadAsync(Blocked(FriendsVmData.BeaId, "Bea"));
        _friends.UnblockResults.Enqueue(FriendsResult.Ok());

        var changes = await CountHeaderChangesAsync(() => _vm.UnblockCommand.ExecuteAsync(_vm.Blocked[0]));

        Assert.Equal(1, changes);
        Assert.True(_vm.IsEmpty);
    }
}
