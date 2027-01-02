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
    /// <summary>Ruta relativa de Tú: se apila sobre la sección actual.</summary>
    public const string Profile = "tu";
    /// <summary>Ruta relativa del formulario de un logro propio: se apila sobre Tú.</summary>
    public const string CustomAchievement = "logro-propio";
    /// <summary>Ruta relativa para ajustar el tiempo de una sesión: se apila sobre Hoy, Plan o Sesión.</summary>
    public const string AdjustTime = "ajustar-tiempo";

    /// <summary>
    /// Destino al pulsar una sección del menú lateral, o <see langword="null"/> si la navegación de Shell ya es la correcta.
    /// Shell guarda una pila por sección y pulsar la actual no hace nada, así que Tú se quedaba encima de Hoy o de Plan:
    /// <list type="bullet">
    /// <item>Con Tú abierto en la sección elegida, se cierra (con las páginas abiertas desde Tú) y queda lo que tapaba.</item>
    /// <item>Pulsar la sección actual, sin Tú, vuelve a su raíz.</item>
    /// </list>
    /// </summary>
    /// <param name="current">Ubicación actual (<c>//hoy/SessionPage/tu</c>).</param>
    /// <param name="target">Ubicación propuesta por Shell, con la pila guardada de la sección elegida.</param>
    public static string? MenuDestination(string? current, string? target)
    {
        if (target is null || !target.StartsWith("//", StringComparison.Ordinal)) return null;
        var segments = target[2..].Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Juntos tiene un nivel más: //juntos/retos es una raíz.
        var rootLength = target.StartsWith(Together + "/", StringComparison.Ordinal) ? 2 : 1;
        var profile = Array.IndexOf(segments, Profile);
        var kept = profile >= rootLength ? profile
            : string.Equals(current, target, StringComparison.Ordinal) ? rootLength
            : segments.Length;
        return kept >= segments.Length ? null : "//" + string.Join('/', segments[..kept]);
    }

    /// <summary>Traduce los alias de transición (<c>//inicio</c> y lo que cuelgue de ella) a la ruta vigente.</summary>
    public static string Normalize(string route)
    {
        if (!route.StartsWith(LegacyToday, StringComparison.Ordinal)) return route;
        var rest = route[LegacyToday.Length..];
        return rest.Length == 0 || rest[0] is '/' or '?' ? Today + rest : route;
    }
}
