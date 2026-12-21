using StudyFlow.Helpers;

namespace StudyFlow.Tests;

public sealed class AvatarViewTests
{
    [Theory]
    [InlineData("Lucía", "L")]
    [InlineData("  ana  maría  pérez ", "AP")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void GetInitials_Name_ReturnsFirstAndLastInitials(string? name, string expected) =>
        Assert.Equal(expected, AvatarView.GetInitials(name));

    // El color es estable (mismo Id → mismo color en todas las ejecuciones) y siempre cae en la paleta de 6.
    [Theory]
    [InlineData("", 2)]                                  // FNV-1a 32 bits: 0x811C9DC5 % 6 + 1.
    [InlineData("a", 5)]                                 // 0xE40C292C % 6 + 1.
    public void GetColorIndex_Seed_IsStableAndInPalette(string seed, int expected)
    {
        var index = AvatarView.GetColorIndex(seed);
        Assert.InRange(index, 1, 6);
        Assert.Equal(index, AvatarView.GetColorIndex(seed));
        Assert.Equal(expected, index);
    }

    // Regresión: Hoy usaba el Id con guiones y la cabecera sin ellos, y la misma persona salía con dos colores.
    [Fact]
    public void SeedFor_SameAccount_GivesSameSeedAsHeader()
    {
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        Assert.Equal("0f8fad5bd9cb469fa16570867728950e", AvatarView.SeedFor(id));
        Assert.Equal(AvatarView.SeedFor(id), AvatarView.SeedFor((Guid?)id));
        Assert.Equal(string.Empty, AvatarView.SeedFor((Guid?)null));
    }
}
