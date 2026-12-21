using StudyFlow.Helpers;

namespace StudyFlow.Tests;

public sealed class MotionPolicyTests
{
    [Theory]
    [InlineData(false, false, 0.2, 0.5, false)] // Primera carga: no se celebra lo que ya estaba.
    [InlineData(true, true, 0.2, 0.5, false)]   // «Reducir movimiento»: valor final sin animar.
    [InlineData(true, false, 0.2, 0.5, true)]   // Sube tras una sesión: se celebra.
    [InlineData(true, false, 0.5, 0.2, false)]  // Baja (semana nueva, sesión borrada): nunca se celebra.
    public void ShouldCelebrateIncrease_Scenario_OnlyRealIncreasesWithMotionAllowed(
        bool enabled, bool reduced, double previous, double current, bool expected) =>
        Assert.Equal(expected, MotionPolicy.ShouldCelebrateIncrease(enabled, reduced, previous, current));
}
