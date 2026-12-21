using Microsoft.Extensions.Logging;

namespace StudyFlow.Helpers;

/// <summary>Tipo de vibración breve: <see cref="Click"/> para acciones normales y <see cref="LongPress"/> para las que cierran algo.</summary>
public enum HapticKind
{
    Click,
    LongPress
}

/// <summary>Respuesta háptica de las acciones principales. Nunca lanza excepciones: si el dispositivo no vibra, no hace nada.</summary>
public interface IHapticService
{
    void Perform(HapticKind kind);
}

/// <summary>
/// Usa <see cref="IHapticFeedback"/> de MAUI (Android e iOS). Debe llamarse desde el hilo principal,
/// como hacen los comandos de los ViewModels.
/// </summary>
public sealed class HapticService(IHapticFeedback feedback, ILogger<HapticService> logger) : IHapticService
{
    public void Perform(HapticKind kind)
    {
        try
        {
            if (!feedback.IsSupported) return;
            feedback.Perform(kind == HapticKind.LongPress ? HapticFeedbackType.LongPress : HapticFeedbackType.Click);
        }
        catch (Exception ex)
        {
            // La vibración es un extra: un fallo (sin permiso, sin vibrador) no debe interrumpir la acción.
            logger.LogDebug(ex, "No se pudo generar la respuesta háptica {Kind}.", kind);
        }
    }
}

/// <summary>Sin respuesta háptica: Windows, Mac Catalyst y tests.</summary>
public sealed class NoHapticService : IHapticService
{
    public void Perform(HapticKind kind)
    {
    }
}
