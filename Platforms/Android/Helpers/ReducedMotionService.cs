using Android.Provider;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using StudyFlow.Helpers;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// <see cref="IReducedMotionService"/> en Android: «Escala de duración de animación» de Opciones de desarrollador o
/// «Quitar animaciones» de Accesibilidad (<c>ANIMATOR_DURATION_SCALE</c> = 0). Se lee en cada consulta para seguir
/// los cambios del sistema. Nunca lanza: ante un fallo, devuelve false (se anima).
/// </summary>
public sealed class ReducedMotionService(ILogger<ReducedMotionService> logger) : IReducedMotionService
{
    private const float DisabledThreshold = 0.0001f;

    public bool IsReducedMotionEnabled
    {
        get
        {
            try
            {
                var resolver = Platform.AppContext.ContentResolver;
                if (resolver is null) return false;
                var scale = Settings.Global.GetFloat(resolver, Settings.Global.AnimatorDurationScale, 1f);
                return scale <= DisabledThreshold;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read ANIMATOR_DURATION_SCALE; animations stay enabled.");
                return false;
            }
        }
    }
}
