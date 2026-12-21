using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using UIKit;

namespace StudyFlow.Platforms.iOS.Helpers;

/// <summary>
/// <see cref="IReducedMotionService"/> en iOS: Ajustes › Accesibilidad › Movimiento › «Reducir movimiento».
/// <see cref="UIAccessibility.IsReduceMotionEnabled"/> es una función de C (<c>UIAccessibilityIsReduceMotionEnabled</c>)
/// sin comprobación de hilo de UIKit, así que se puede leer desde cualquier hilo. Se lee en cada consulta para seguir
/// los cambios del sistema. Nunca lanza: ante un fallo, devuelve false (se anima).
/// </summary>
public sealed class ReducedMotionService(ILogger<ReducedMotionService> logger) : IReducedMotionService
{
    public bool IsReducedMotionEnabled
    {
        get
        {
            try
            {
                return UIAccessibility.IsReduceMotionEnabled;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read UIAccessibility.IsReduceMotionEnabled; animations stay enabled.");
                return false;
            }
        }
    }
}
