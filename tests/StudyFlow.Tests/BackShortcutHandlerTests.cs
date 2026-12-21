using Microsoft.Extensions.Logging.Abstractions;
using StudyFlow.Helpers;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class BackShortcutHandlerTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task EscShortcut_DependingOnBackStack_GoesBackOnlyFromDetailPage(bool canGoBack, bool expectedBack)
    {
        var shortcuts = new KeyboardShortcutDispatcher();
        var navigation = new FakeNavigationService { CanGoBack = canGoBack };
        using var handler = new BackShortcutHandler(shortcuts, navigation, NullLogger<BackShortcutHandler>.Instance);
        handler.Start();

        var handled = shortcuts.Dispatch(KeyboardShortcut.GoBack);
        await handler.LastNavigation;

        string[] expectedRoutes = expectedBack ? [".."] : [];
        Assert.Equal(expectedBack, handled);
        Assert.Equal(expectedRoutes, navigation.Navigations.Select(n => n.Route));
    }
}
