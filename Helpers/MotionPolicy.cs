namespace StudyFlow.Helpers;

/// <summary>Tipos de animación de design-system §13, cada uno con su duración.</summary>
public enum MotionKind
{
    /// <summary>Pulsaciones y estados: 120 ms.</summary>
    Press,
    /// <summary>Entrada de pantalla (<see cref="FadeInBehavior"/>): 200 ms.</summary>
    Entrance,
    /// <summary>Celebraciones (anillo, cifra, racha, distintivo): 600 ms.</summary>
    Celebration
}

/// <summary>
/// Decide si se anima y cuánto dura. Lógica pura, sin MAUI, para poder probarla.
/// Con «reducir movimiento» activo no hay ninguna animación: los valores se ponen directamente en su estado final.
/// </summary>
public static class MotionPolicy
{
    public const uint PressMs = 120;
    public const uint EntranceMs = 200;
    public const uint CelebrationMs = 600;

    public static uint DurationFor(MotionKind kind) => kind switch
    {
        MotionKind.Press => PressMs,
        MotionKind.Entrance => EntranceMs,
        _ => CelebrationMs
    };

    /// <summary>Animación sin condición previa (entrada, pulsación, aparición del distintivo).</summary>
    public static bool ShouldAnimate(bool reducedMotion) => !reducedMotion;

    /// <summary>
    /// Celebración de un valor que sube (anillo, cifra del Hero, racha): solo si la vista lo permite
    /// (<paramref name="enabled"/>, p. ej. después de la primera carga), el sistema no pide reducir el movimiento y el
    /// valor sube de verdad. Bajar (sesión borrada, semana nueva) nunca se celebra.
    /// </summary>
    public static bool ShouldCelebrateIncrease(bool enabled, bool reducedMotion, double previous, double current) =>
        enabled && !reducedMotion && current > previous;
}
