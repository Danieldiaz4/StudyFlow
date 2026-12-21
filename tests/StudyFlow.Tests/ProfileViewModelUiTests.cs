using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Vitrina (posiciones de subir y bajar) y alias rechazado con borrador.</summary>
public sealed class ProfileViewModelUiTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
    private readonly TestDatabase _database = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeAccountService _accounts = new();
    private readonly FakeNavigationService _navigation = new();
    private readonly AchievementService _service;
    private readonly ProfileViewModel _viewModel;

    public ProfileViewModelUiTests()
    {
        _service = new AchievementService(_database.Db, _time, new AchievementEvaluator());
        _viewModel = new ProfileViewModel(_service, _dialogs, _accounts, _navigation, NullLogger<ProfileViewModel>.Instance);
    }

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    // 11 sesiones de 1 min en días seguidos, marcadas como de catálogo anterior (reconocimiento histórico).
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

    private async Task FeatureAsync(params string[] ids)
    {
        foreach (var id in ids) await _viewModel.AddFeaturedCommand.ExecuteAsync(Item(id));
    }

    // ===================== Vitrina: subir y bajar =====================

    [Fact]
    public async Task CanMoveUpDown_ThreeFeatured_DependOnPosition()
    {
        await SeedUnlocksAsync();
        await _viewModel.InitializeAsync();
        await FeatureAsync("first-session", "sessions-10", "days-7");

        Assert.False(Item("first-session").CanMoveUp);
        Assert.True(Item("first-session").CanMoveDown);
        Assert.True(Item("sessions-10").CanMoveUp);
        Assert.True(Item("sessions-10").CanMoveDown);
        Assert.True(Item("days-7").CanMoveUp);
        Assert.False(Item("days-7").CanMoveDown);
    }

    // ===================== Alias rechazado =====================

    [Fact]
    public async Task EditAliasCommand_TooLong_ReopensDialogWithTypedTextAndReason()
    {
        await _database.Db.SaveLocalProfileAsync(new LocalProfile { Alias = "Previo" });
        await _viewModel.InitializeAsync();
        var tooLong = new string('a', 31);
        _dialogs.PromptResults.Enqueue(tooLong);
        _dialogs.PromptResults.Enqueue(null); // el usuario cancela tras leer el motivo

        await _viewModel.EditAliasCommand.ExecuteAsync();

        Assert.Equal(2, _dialogs.Prompts.Count);
        Assert.Equal("Previo", _dialogs.Prompts[0].InitialValue);
        Assert.Equal(tooLong, _dialogs.Prompts[1].InitialValue);
        Assert.Contains("30", _dialogs.Prompts[1].Message);
        Assert.Equal("Previo", (await _database.Db.GetLocalProfileAsync()).Alias);
    }
}
