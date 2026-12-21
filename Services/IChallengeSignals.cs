namespace StudyFlow.Services;

/// <summary>
/// Aviso hacia los retos cooperativos para enviar las contribuciones pendientes. Vuelve al momento, nunca lanza y hace el
/// trabajo en segundo plano: sin cuenta, sin red o sin servidor no ralentiza ni rompe el estudio. Lo implementa
/// <see cref="ChallengesService"/>; no se llama desde los ViewModels de estudio: <see cref="DeferredSharingSignals"/> lo
/// reenvía en los mismos puntos que <see cref="ISharingSignals.StudySessionFinished"/> y
/// <see cref="ISharingSignals.RequestFlush"/> (fin de una sesión, apertura de la app y vuelta a primer plano).
/// </summary>
public interface IChallengeSignals
{
    /// <summary>Pide una sincronización de contribuciones (se agrupa con la que esté en curso).</summary>
    void RequestContributionSync();
}
