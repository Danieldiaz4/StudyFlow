using System.Globalization;

namespace StudyFlow.Helpers;

/// <summary>
/// Devuelve <see cref="TrueObject"/> o <see cref="FalseObject"/> según un booleano. En Plan elige el estilo de la tarjeta
/// de objetivo: tocable (con PointerOver) solo en lista y detalle, donde tocarla abre el detalle; en Compacto y Medio,
/// una <c>Card</c> sin hover porque tocarla no hace nada.
/// </summary>
public sealed class BoolToObjectConverter : IValueConverter
{
    public object? TrueObject { get; set; }
    public object? FalseObject { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? TrueObject : FalseObject;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
