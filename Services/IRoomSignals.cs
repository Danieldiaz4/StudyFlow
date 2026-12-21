namespace StudyFlow.Services;

/// <summary>
/// Aviso del ciclo de vida hacia las salas (al abrir la app y al volver a primer plano), reenviado por
/// <see cref="DeferredSharingSignals.RequestFlush"/>. Vuelve al momento y nunca lanza.
/// </summary>
public interface IRoomSignals
{
    /// <summary>Recupera (o finaliza) la sala guardada en local en segundo plano. Varias peticiones seguidas comparten una pasada.</summary>
    void RequestRecovery();
}
