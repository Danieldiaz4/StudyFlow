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

    // Tú se quedaba encima de la sección y pulsarla otra vez no hacía nada (comentario de los primeros usuarios).
    [Theory]
    [InlineData("//hoy/SessionPage/tu", "//hoy/SessionPage/tu", "//hoy/SessionPage")]
    [InlineData("//plan", "//hoy/tu/cuenta", "//hoy")]
    [InlineData("//juntos/salas/sala", "//juntos/salas/sala", "//juntos/salas")]
    [InlineData("//plan", "//hoy/SessionPage", null)]
    public void MenuDestination_SectionPicked_ClosesProfileOrReturnsToRoot(string current, string target, string? expected) =>
        Assert.Equal(expected, AppRoutes.MenuDestination(current, target));
}
