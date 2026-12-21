using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>
/// Buzón de celebraciones reclamadas en la BD que ninguna pantalla ha presentado todavía. Inicio y Sesión
/// reclaman a través de él y recogen el lote solo cuando pueden mostrarlo; si la pantalla dejó de verse
/// mientras se reclamaba, el lote se queda aquí para la siguiente.
/// </summary>
/// <remarks>
/// La BD marca el lote como consumido al reclamarlo («como máximo una celebración»). El buzón solo vive en
/// memoria: si el proceso muere con un lote sin recoger, ese banner no se verá y los logros siguen en el perfil
/// (decisión aceptada en el plan, §3). Los lotes de otra generación de datos (copia restaurada) se descartan
/// tanto al guardar como al recoger.
/// </remarks>
public sealed class CelebrationInbox(IAchievementService achievements)
{
    // Las reclamaciones van en serie: quien reclama después encuentra ya en el buzón el lote de la anterior.
    private readonly SemaphoreSlim _claimLock = new(1, 1);
    private readonly Lock _gate = new();
    private CelebrationBatch? _pending;

    /// <summary>
    /// Reclama en la BD las celebraciones pendientes y las une a lo que ya hubiera en el buzón. No entrega nada:
    /// la pantalla comprueba después si sigue pudiendo mostrar el banner y llama a <see cref="TakePending"/>.
    /// </summary>
    public async Task ClaimAsync()
    {
        await _claimLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var claimed = await achievements.ClaimCelebrationsAsync().ConfigureAwait(false);
            Return(claimed);
        }
        finally { _claimLock.Release(); }
    }

    /// <summary>Retira y devuelve el lote sin presentar de la generación actual; <c>null</c> si no hay ninguno.</summary>
    public CelebrationBatch? TakePending()
    {
        lock (_gate)
        {
            var batch = _pending;
            _pending = null;
            return batch is { AchievementIds.Count: > 0 } && batch.Generation == achievements.DataGeneration ? batch : null;
        }
    }

    /// <summary>
    /// Deposita en el buzón un lote recién reclamado en la BD: se une al pendiente sin repetir logros y se descarta
    /// si es de otra generación de datos. Solo lo usa <see cref="ClaimAsync"/> (y los tests, para preparar el buzón).
    /// </summary>
    /// <remarks>
    /// No sirve para devolver un banner ya presentado: una pantalla que recogió el lote con
    /// <see cref="TakePending"/> lo conserva hasta que se cierra; devolverlo aquí lo mostraría dos veces.
    /// </remarks>
    internal void Return(CelebrationBatch batch)
    {
        lock (_gate) _pending = CelebrationBatch.Merge(_pending, batch, achievements.DataGeneration);
    }
}
