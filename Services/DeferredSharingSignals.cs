using Microsoft.Extensions.Logging;
using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Reenvía los avisos a la implementación real, que se crea la primera vez que llega uno y en un hilo de fondo. Así los
/// servicios de estudio (resueltos al arrancar) no crean en el arranque <see cref="SharingService"/>, ni con él la
/// <see cref="Data.Conexion"/> y su <see cref="HttpClient"/>. Nunca lanza.
/// <para>
/// Si se indica <paramref name="challenges"/>, los mismos puntos piden además la sincronización de contribuciones a retos
/// (<see cref="IChallengeSignals"/>): al terminar una sesión (<see cref="StudySessionFinished"/>) y al abrir la app o
/// volver a primer plano (<see cref="RequestFlush"/>). Cada destino se crea por separado: un fallo en uno no afecta al otro.
/// </para>
/// <para>
/// Si se indica <paramref name="rooms"/>, <see cref="RequestFlush"/> pide además la recuperación de la sala de estudio
/// guardada (<see cref="IRoomSignals"/>).
/// </para>
/// </summary>
public sealed class DeferredSharingSignals(
    Func<ISharingSignals> factory,
    ILogger<DeferredSharingSignals> logger,
    Func<IChallengeSignals>? challenges = null,
    Func<IRoomSignals>? rooms = null) : ISharingSignals
{
    // PublicationOnly: si la creación falla, el fallo no se memoriza y el siguiente aviso lo vuelve a intentar. Las
    // fábricas resuelven singletons del contenedor, así que una carrera entre dos hilos acaba en la misma instancia.
    private readonly Lazy<ISharingSignals> _target = new(factory, LazyThreadSafetyMode.PublicationOnly);
    private readonly Lazy<IChallengeSignals>? _challenges =
        challenges is null ? null : new(challenges, LazyThreadSafetyMode.PublicationOnly);
    private readonly Lazy<IRoomSignals>? _rooms =
        rooms is null ? null : new(rooms, LazyThreadSafetyMode.PublicationOnly);

    public void AchievementsUnlocked(IReadOnlyList<string> achievementIds)
    {
        ArgumentNullException.ThrowIfNull(achievementIds);
        if (achievementIds.Count == 0) return;
        var ids = achievementIds.ToArray();
        Forward(_target, target => target.AchievementsUnlocked(ids), "la capa social");
    }

    public void StudySessionFinished(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Forward(_target, target => target.StudySessionFinished(session), "la capa social");
        if (session.DurationSeconds > 0) RequestContributionSync();
    }

    public void RequestFlush()
    {
        Forward(_target, target => target.RequestFlush(), "la capa social");
        RequestContributionSync();
        if (_rooms is not null) Forward(_rooms, target => target.RequestRecovery(), "las salas");
    }

    private void RequestContributionSync()
    {
        if (_challenges is not null) Forward(_challenges, target => target.RequestContributionSync(), "los retos");
    }

    private void Forward<T>(Lazy<T> lazy, Action<T> action, string destination)
    {
        if (lazy.IsValueCreated)
        {
            Invoke(lazy, action, destination);
            return;
        }
        _ = Task.Run(() => Invoke(lazy, action, destination));
    }

    private void Invoke<T>(Lazy<T> lazy, Action<T> action, string destination)
    {
        try
        {
            action(lazy.Value);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo entregar un aviso a {Destination}.", destination);
        }
    }
}
