using StudyFlow.Helpers;

namespace StudyFlow.Tests;

public sealed class FireSimulationTests
{
    [Fact]
    public void Level_BurningAndEmbers_ChangesTheLightAndNeverTouchesTheImageEdge()
    {
        var fire = new FireSimulation(seed: 5);
        var image = new uint[FireSimulation.ImageWidth * FireSimulation.ImageHeight];

        for (var i = 0; i < 40; i++) fire.Step();
        fire.Render(image);
        var burning = fire.Light;
        Assert.Contains(image, pixel => pixel >> 24 > 200);
        // Una llama cortada en el borde se vería como un recuadro sobre la escena.
        Assert.All(image[..FireSimulation.ImageWidth], pixel => Assert.Equal(0u, pixel));

        fire.Level = 0;
        for (var i = 0; i < 40; i++) fire.Step();
        Assert.True(fire.Light < burning / 3, $"{fire.Light} frente a {burning}");
    }
}
