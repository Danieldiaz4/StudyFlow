using StudyFlow.Services;

namespace StudyFlow.Tests;

public sealed class AppRoutesTests
{
    // //inicio es el alias de transición de Hoy (fase 3); lo demás no se toca.
    [Theory]
    [InlineData("//inicio", "//hoy")]
    [InlineData("//inicio/SessionPage?x=1", "//hoy/SessionPage?x=1")]
    [InlineData("//inicios", "//inicios")]
    [InlineData("//juntos/amigos", "//juntos/amigos")]
    public void Normalize_LegacyTodayRoute_MapsToToday(string route, string expected) =>
        Assert.Equal(expected, AppRoutes.Normalize(route));
}
