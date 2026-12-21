namespace StudyFlow.Services;

/// <summary>
/// Rutas absolutas de las secciones de Shell (docs/design-system.md §5 v2): Hoy, Plan, Juntos (con sus cuatro
/// subsecciones) y Progreso. Las páginas de detalle se abren con su <c>Route</c> relativo.
/// </summary>
public static class AppRoutes
{
    public const string Today = "//hoy";
    /// <summary>Nombre anterior de Hoy. Se acepta durante la transición y se traduce a <see cref="Today"/>.</summary>
    public const string LegacyToday = "//inicio";
    public const string Plan = "//plan";
    public const string Together = "//juntos";
    public const string Activity = "//juntos/actividad";
    public const string Rooms = "//juntos/salas";
    public const string Challenges = "//juntos/retos";
    public const string Friends = "//juntos/amigos";
    public const string Progress = "//progreso";

    /// <summary>Traduce los alias de transición (<c>//inicio</c> y lo que cuelgue de ella) a la ruta vigente.</summary>
    public static string Normalize(string route)
    {
        if (!route.StartsWith(LegacyToday, StringComparison.Ordinal)) return route;
        var rest = route[LegacyToday.Length..];
        return rest.Length == 0 || rest[0] is '/' or '?' ? Today + rest : route;
    }
}
