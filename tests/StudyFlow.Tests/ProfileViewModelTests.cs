using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class ProfileViewModelTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly AchievementService _service;
    private readonly ProfileViewModel _viewModel;

    public ProfileViewModelTests()
    {
        _service = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        _viewModel = new ProfileViewModel(_service, _dialogs, _accounts, _navigation, NullLogger<ProfileViewModel>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    // 11 sesiones de 1 min en días seguidos: desbloquea primer paso, diez pasos, 7 días y racha de 3.
    // Se marcan como de una versión anterior del catálogo (sesiones previas a la incorporación), así el reconocimiento es histórico.
    private async Task SeedUnlocksAsync()
    {
        for (var i = 1; i <= 11; i++)
            await _database.Db.SaveSessionAsync(new StudySession
            {
                GoalId = "goal", StartedAtUtc = Now.UtcDateTime.AddDays(-i), DurationSeconds = 60
            });
        _database.ExecuteRaw("UPDATE AchievementEvaluationState SET CatalogVersion = 0 WHERE Id = 1");
    }

    private AchievementItem Item(string id) => Assert.Single(_viewModel.Items, i => i.Id == id);

    [Fact]
    public async Task InitializeAsync_NoHistory_ShowsCatalogDefaultNameAndEmptyState()
    {
        await _viewModel.InitializeAsync();

        Assert.Equal(12, _viewModel.Items.Count);
        Assert.Equal("Tú", _viewModel.DisplayName);
        Assert.True(_viewModel.IsEmpty);
        Assert.True(_viewModel.NoFeatured);
        Assert.False(_viewModel.HasError);
        Assert.All(_viewModel.Items, i => Assert.False(i.CanFeature));
        Assert.Equal("0 de 1", Item("first-session").ProgressLabel);
    }

    [Fact]
    public async Task InitializeAsync_HistoricalUnlocks_ShowRecognitionTextAndCanFeature()
    {
        await SeedUnlocksAsync();

        await _viewModel.InitializeAsync();

        var first = Item("first-session");
        Assert.True(first.IsUnlocked);
        Assert.True(first.CanFeature);
        Assert.Equal("Desbloqueado", first.Status);
        Assert.Equal("Reconocido al incorporar los logros", first.Recognition);
        Assert.Equal(1, first.Progress);
        Assert.False(_viewModel.IsEmpty);
        Assert.False(Item("sessions-25").IsUnlocked);
        Assert.Equal("11 de 25", Item("sessions-25").ProgressLabel);
    }

    [Fact]
    public async Task EditAliasCommand_UnicodeAlias_SavesTrimmedAndShowsIt()
    {
        await _viewModel.InitializeAsync();
        _dialogs.PromptResults.Enqueue("  Ana 🧠  ");

        await _viewModel.EditAliasCommand.ExecuteAsync();

        Assert.Equal("Ana 🧠", _viewModel.DisplayName);
        Assert.Equal("Ana 🧠", (await _database.Db.GetLocalProfileAsync()).Alias);
    }

    [Fact]
    public async Task EditAliasCommand_ReloadStartedWhileDialogOpen_ReopensDialogWithDraftAndReason()
    {
        await _database.Db.SaveLocalProfileAsync(new LocalProfile { Alias = "Previo" });
        var gated = new GatedAchievementService(_service);
        var viewModel = new ProfileViewModel(gated, _dialogs, _accounts, _navigation, NullLogger<ProfileViewModel>.Instance);
        await viewModel.InitializeAsync();
        var gate = new TaskCompletionSource<string?>();
        _dialogs.PromptGate = gate;
        var editing = viewModel.EditAliasCommand.ExecuteAsync();
        Assert.Single(_dialogs.Prompts);

        // Una recarga que sigue en curso (IsBusy) cuando el usuario confirma el alias.
        gated.ProfileGate = new TaskCompletionSource();
        gated.ProfileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloading = viewModel.InitializeAsync();
        await gated.ProfileStarted.Task;
        Assert.True(viewModel.IsBusy);

        // Se retira la puerta antes de completarla: el segundo diálogo responde null y el bucle termina.
        _dialogs.PromptGate = null;
        _dialogs.PromptResults.Enqueue(null);
        gate.SetResult("Nuevo");
        await editing;

        Assert.Equal(2, _dialogs.Prompts.Count);
        Assert.Equal("Nuevo", _dialogs.Prompts[1].InitialValue);
        Assert.Contains("se está actualizando", _dialogs.Prompts[1].Message);
        Assert.Equal("El perfil se está actualizando. Inténtalo de nuevo.", viewModel.ErrorMessage);
        Assert.Equal("Previo", (await _database.Db.GetLocalProfileAsync()).Alias);

        gated.ProfileGate.SetResult();
        await reloading;
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task AddFeaturedCommand_UpToThree_RejectsFourthWithMessage()
    {
        await SeedUnlocksAsync();
        await _viewModel.InitializeAsync();

        foreach (var id in new[] { "first-session", "sessions-10", "days-7" })
            await _viewModel.AddFeaturedCommand.ExecuteAsync(Item(id));
        await _viewModel.AddFeaturedCommand.ExecuteAsync(Item("streak-3"));

        Assert.Equal(["first-session", "sessions-10", "days-7"], _viewModel.Featured.Select(f => f.Id));
        Assert.Contains("tres", _viewModel.ErrorMessage);
        Assert.Equal(["first-session", "sessions-10", "days-7"],
            (await _database.Db.GetFeaturedAchievementsAsync()).Select(f => f.AchievementId));
    }

    [Fact]
    public async Task MoveAndRemoveCommands_ReorderAndRemovePersistently()
    {
        await SeedUnlocksAsync();
        await _viewModel.InitializeAsync();
        await _viewModel.AddFeaturedCommand.ExecuteAsync(Item("first-session"));
        await _viewModel.AddFeaturedCommand.ExecuteAsync(Item("sessions-10"));

        await _viewModel.MoveUpCommand.ExecuteAsync(_viewModel.Featured[1]);
        Assert.Equal(["sessions-10", "first-session"], _viewModel.Featured.Select(f => f.Id));

        await _viewModel.MoveDownCommand.ExecuteAsync(_viewModel.Featured[1]); // ya es el último: no cambia
        Assert.Equal(["sessions-10", "first-session"], _viewModel.Featured.Select(f => f.Id));

        await _viewModel.RemoveFeaturedCommand.ExecuteAsync(_viewModel.Featured[0]);
        Assert.Equal(["first-session"], _viewModel.Featured.Select(f => f.Id));
        Assert.Equal(["first-session"], (await _database.Db.GetFeaturedAchievementsAsync()).Select(f => f.AchievementId));
        Assert.False(Item("first-session").CanFeature);
        Assert.True(Item("sessions-10").CanFeature);
    }
}
