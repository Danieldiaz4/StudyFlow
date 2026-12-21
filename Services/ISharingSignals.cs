using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Avisos del flujo de estudio y del ciclo de vida hacia la capa social, sin acoplarlos a la red. Todos vuelven al
/// momento, nunca lanzan y hacen su trabajo en segundo plano: sin cuenta, sin red o sin servidor no ralentizan ni
/// rompen el estudio (los fallos solo se registran). Lo implementa <see cref="SharingService"/>; en DI se registra
/// <see cref="DeferredSharingSignals"/>, que crea el servicio la primera vez que hace falta y fuera del hilo de la UI.
/// </summary>
public interface ISharingSignals
{
    /// <summary>
    /// Logros recién concedidos y no históricos (los acaba de guardar <see cref="AchievementService"/>). Se encolan si hay
    /// sesión y «Compartir automáticamente los logros nuevos» está activo.
    /// </summary>
    void AchievementsUnlocked(IReadOnlyList<string> achievementIds);

    /// <summary>
    /// Sesión recién guardada. Si con ella la meta semanal global de la semana actual pasa a cumplida, hay sesión y
    /// «Compartir automáticamente las metas semanales» está activo, se encola la publicación de la meta.
    /// </summary>
    void StudySessionFinished(StudySession session);

    /// <summary>Reintenta la cola de envíos (al abrir la app y al volver a primer plano).</summary>
    void RequestFlush();
}
