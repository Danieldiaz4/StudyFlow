using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using Windows.UI.ViewManagement;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// <see cref="IReducedMotionService"/> en Windows: Configuración › Accesibilidad › Efectos visuales › «Efectos de
/// animación» (<see cref="UISettings.AnimationsEnabled"/>). Una sola instancia de <see cref="UISettings"/>, creada la
/// primera vez que se consulta; el valor se lee en cada consulta para seguir los cambios del sistema.
/// Nunca lanza: ante un fallo, devuelve false (se anima).
/// </summary>
public sealed class ReducedMotionService(ILogger<ReducedMotionService> logger) : IReducedMotionService
{
    private readonly Lazy<UISettings> _settings = new(() => new UISettings());

    public bool IsReducedMotionEnabled
    {
        get
        {
            try
            {
                return !_settings.Value.AnimationsEnabled;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read UISettings.AnimationsEnabled; animations stay enabled.");
                return false;
            }
        }
    }
}
