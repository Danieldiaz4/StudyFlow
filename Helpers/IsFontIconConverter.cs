using System.Globalization;

namespace StudyFlow.Helpers;

/// <summary>
/// <see langword="true"/> si el icono es un <see cref="FontImageSource"/>. En el menú lateral de <c>AppShell</c> decide
/// entre el glifo (Hoy, Plan, Progreso) y el <c>Path</c> de <see cref="IconGeometries"/> (Juntos). Con
/// <c>ConverterParameter=Invert</c> devuelve lo contrario.
/// </summary>
public sealed class IsFontIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FontImageSource ^ (parameter as string == "Invert");

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
