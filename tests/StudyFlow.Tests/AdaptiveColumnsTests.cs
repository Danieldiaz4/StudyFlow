using StudyFlow.Helpers;

namespace StudyFlow.Tests;

/// <summary>Rejilla adaptativa: columnas según el ancho disponible (docs/design-system.md §9).</summary>
public sealed class AdaptiveColumnsTests
{
    [Theory]
    [InlineData(560, 1)]                        // Compacto: no caben dos de 280 con 16 de separación (576).
    [InlineData(576, 2)]                        // Límite exacto de dos columnas.
    [InlineData(2000, 3)]                       // Muy ancho: nunca más de MaxColumns.
    [InlineData(double.PositiveInfinity, 3)]    // Sin límite de ancho: MaxColumns.
    public void CalculateColumns_AvailableWidth_ReturnsColumnsThatFit(double width, int expected)
    {
        Assert.Equal(expected, AdaptiveColumns.CalculateColumns(width, minColumnWidth: 280, spacing: 16, maxColumns: 3));
    }
}
