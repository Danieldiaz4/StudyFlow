namespace StudyFlow.Api.Infrastructure;

/// <summary>
/// Marca un endpoint con un límite por IP (<see cref="Options.IpRateLimitOptions"/> con nombre
/// <see cref="OptionsName"/>) que aplica el limitador global, encadenado con la política del endpoint.
/// </summary>
internal sealed record IpRateLimitMetadata(string OptionsName);

internal static class IpRateLimitEndpointExtensions
{
    /// <summary>
    /// Añade un cubo por IP además de la política de <c>RequireRateLimiting</c>: la petición debe pasar los dos.
    /// Como el limitador va tras la autorización, una petición sin token recibe 401 sin gastar cupo.
    /// </summary>
    public static TBuilder RequireIpRateLimiting<TBuilder>(this TBuilder builder, string optionsName)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new IpRateLimitMetadata(optionsName));
}
