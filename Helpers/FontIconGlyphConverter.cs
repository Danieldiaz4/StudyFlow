using System.Globalization;

namespace StudyFlow.Helpers;

/// <summary>
/// Saca el glifo de un <see cref="FontImageSource"/> para pintarlo en un <see cref="Label"/> cuyo color y fuente
/// (contorno o relleno) cambian con el estado, como en las filas del menú lateral de <c>AppShell</c>.
/// </summary>
public sealed class FontIconGlyphConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as FontImageSource)?.Glyph ?? string.Empty;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
