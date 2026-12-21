namespace StudyFlow.Helpers;

/// <summary>
/// Preferencia del sistema «reducir movimiento» (design-system §13). Implementaciones nativas en
/// <c>Platforms/&lt;OS&gt;/Helpers/ReducedMotionService</c>: Android <c>ANIMATOR_DURATION_SCALE</c>,
/// iOS <c>UIAccessibility.IsReduceMotionEnabled</c> y Windows <c>UISettings.AnimationsEnabled</c>.
/// Se lee en cada consulta para seguir los cambios del sistema sin reiniciar. Nunca lanza: ante un fallo, devuelve false.
/// </summary>
public interface IReducedMotionService
{
    bool IsReducedMotionEnabled { get; }
}

/// <summary>Sin preferencia del sistema (Mac Catalyst y tests): siempre anima.</summary>
public sealed class NoReducedMotionService : IReducedMotionService
{
    public bool IsReducedMotionEnabled => false;
}

/// <summary>
/// Acceso de las vistas a <see cref="IReducedMotionService"/>. Los behaviors y controles los crea el XAML, no la DI,
/// así que <c>App</c> registra aquí el servicio al arrancar. Sin registrar, se anima (comportamiento previo).
/// Solo para la capa de vista: los ViewModels reciben el servicio por constructor si lo necesitan.
/// </summary>
public static class Motion
{
    private static IReducedMotionService? _service;

    public static void Initialize(IReducedMotionService service) => _service = service;

    /// <summary>True si el sistema pide reducir el movimiento: entonces no se anima nada.</summary>
    public static bool IsReduced => _service?.IsReducedMotionEnabled ?? false;
}
