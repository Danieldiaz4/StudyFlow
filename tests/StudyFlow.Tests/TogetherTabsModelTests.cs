using StudyFlow.Services;
using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

public sealed class TogetherTabsModelTests
{
    // En escritorio es la única forma de llegar a Salas, Retos y Amigos: cada opción va a su ruta absoluta de Juntos.
    [Theory]
    [InlineData("salas", AppRoutes.Rooms)]
    [InlineData("retos", AppRoutes.Challenges)]
    [InlineData("amigos", AppRoutes.Friends)]
    public async Task SelectCommand_OtherTab_NavigatesToAbsoluteRoute(string route, string expected)
    {
        var navigation = new FakeNavigationService();
        var model = new TogetherTabsModel(navigation, ActivityViewModel.Route, _ => Task.CompletedTask);

        await model.SelectCommand.ExecuteAsync(model.Tabs.Single(t => t.Route == route));

        Assert.Equal(expected, Assert.Single(navigation.Navigations).Route);
    }

    [Fact]
    public async Task SelectCommand_CurrentTab_DoesNotNavigate()
    {
        var navigation = new FakeNavigationService();
        var model = new TogetherTabsModel(navigation, RoomsViewModel.Route, _ => Task.CompletedTask);

        var current = Assert.Single(model.Tabs, t => t.IsCurrent);
        await model.SelectCommand.ExecuteAsync(current);

        Assert.Equal(RoomsViewModel.Route, current.Route);
        Assert.Empty(navigation.Navigations);
    }
}
