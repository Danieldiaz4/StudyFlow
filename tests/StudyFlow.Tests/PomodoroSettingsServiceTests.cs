using StudyFlow.Models;
using StudyFlow.Services;
using StudyFlow.Tests.Fakes;

namespace StudyFlow.Tests;

public sealed class PomodoroSettingsServiceTests
{
    private readonly FakePreferences _preferences = new();
    private readonly PomodoroSettingsService _settings;

    public PomodoroSettingsServiceTests() => _settings = new PomodoroSettingsService(_preferences);

    [Fact]
    public void SavePlan_ValidMinutes_IsReadBack()
    {
        var saved = _settings.SavePlan(50, 10);

        Assert.Equal(new PomodoroPlan(50, 10), saved);
        Assert.Equal(saved, new PomodoroSettingsService(_preferences).Plan);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(25, PomodoroPlan.MaxBreakMinutes + 1)]
    public void SavePlan_OutOfRange_ThrowsAndKeepsPrevious(int study, int rest)
    {
        _settings.SavePlan(40, 8);

        Assert.Throws<ArgumentOutOfRangeException>(() => _settings.SavePlan(study, rest));
        Assert.Equal(new PomodoroPlan(40, 8), _settings.Plan);
    }
}
