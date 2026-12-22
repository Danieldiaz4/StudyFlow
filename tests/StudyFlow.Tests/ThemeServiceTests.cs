using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class ThemeServiceTests
{
    private readonly FakePreferences _preferences = new();

    [Fact]
    public void Save_NewTheme_PersistsAndNotifiesOnce()
    {
        var service = new ThemeService(_preferences);
        var changes = 0;
        service.Changed += (_, _) => changes++;

        service.Save(AppTheme.Dark);
        service.Save(AppTheme.Dark);

        Assert.Equal(1, changes);
        Assert.Equal(AppTheme.Dark, new ThemeService(_preferences).Theme);
    }

    [Fact]
    public void Theme_UnknownStoredValue_FollowsSystem()
    {
        _preferences.Set(ThemeService.ThemeKey, 99);

        Assert.Equal(AppTheme.Unspecified, new ThemeService(_preferences).Theme);
    }
}
