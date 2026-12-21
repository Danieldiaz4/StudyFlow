using StudyFlow.Tests.Fakes;
using StudyFlow.ViewModel;

namespace StudyFlow.Tests;

/// <summary>Espera de 60 s entre envíos de códigos: cuenta atrás, reinicio, liberación del temporizador y avisos.</summary>
public sealed class CodeResendCooldownTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Start_CountsDownOncePerSecondAndStopsAtZero()
    {
        using var cooldown = new CodeResendCooldown(_time);
        var changes = 0;
        cooldown.Changed += (_, _) => changes++;

        cooldown.Start();
        Assert.Equal(60, cooldown.RemainingSeconds);
        Assert.True(cooldown.IsActive);

        for (var i = 0; i < 60; i++) _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(0, cooldown.RemainingSeconds);
        Assert.False(cooldown.IsActive);
        Assert.Equal(61, changes);

        _time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(61, changes);
    }

    [Fact]
    public void Suspend_StopsTicksAndResumeRecalculates()
    {
        using var cooldown = new CodeResendCooldown(_time);
        cooldown.Start();
        cooldown.Suspend();
        var changes = 0;
        cooldown.Changed += (_, _) => changes++;

        _time.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(0, changes);

        cooldown.Resume();
        Assert.False(cooldown.IsActive);
        Assert.Equal(1, changes);
    }
}
