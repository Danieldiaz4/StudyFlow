using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>«Privacidad» desde «Cuenta»: solo con sesión y con error visible si la navegación falla.</summary>
public sealed class AccountViewModelOpenPrivacyTests : IAsyncDisposable
{
    private readonly TestDatabase _database = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccessibilityAnnouncer _announcer = new();

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    private static AccountInfo Ana() => new(FakeApiHandler.AnaId, "ana@studyflow.test", "Ana");

    private AccountViewModel Create(INavigationService navigation) =>
        new(_accounts, _database.Db, _dialogs, _announcer, navigation, NullLogger<AccountViewModel>.Instance);

    [Fact]
    public async Task OpenPrivacyCommand_SignedIn_NavigatesToPrivacyRoute()
    {
        var navigation = new FakeNavigationService();
        var viewModel = Create(navigation);
        _accounts.Current = Ana();
        await viewModel.InitializeAsync();

        Assert.True(viewModel.OpenPrivacyCommand.CanExecute(null));
        await viewModel.OpenPrivacyCommand.ExecuteAsync();

        var navigated = Assert.Single(navigation.Navigations);
        Assert.Equal(PrivacyViewModel.Route, navigated.Route);
        Assert.Null(navigated.Parameters);
    }
}
