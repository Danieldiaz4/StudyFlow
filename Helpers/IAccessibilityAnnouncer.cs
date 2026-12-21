using Microsoft.Extensions.Logging;

namespace StudyFlow.Helpers;

/// <summary>Anuncia un texto a los lectores de pantalla sin que el ViewModel dependa de las APIs de MAUI.</summary>
public interface IAccessibilityAnnouncer
{
    /// <summary>Nunca lanza excepciones: sin lector de pantalla activo no hace nada.</summary>
    void Announce(string message);
}

/// <summary>Usa <see cref="ISemanticScreenReader"/> de MAUI (TalkBack, VoiceOver y Narrador), siempre en el hilo principal.</summary>
public sealed class SemanticScreenReaderAnnouncer(ISemanticScreenReader screenReader, ILogger<SemanticScreenReaderAnnouncer> logger)
    : IAccessibilityAnnouncer
{
    public void Announce(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (MainThread.IsMainThread) AnnounceCore(message);
        else MainThread.BeginInvokeOnMainThread(() => AnnounceCore(message));
    }

    private void AnnounceCore(string message)
    {
        try
        {
            screenReader.Announce(message);
        }
        catch (Exception ex)
        {
            // El anuncio es un extra: el banner sigue en pantalla y se puede leer sin límite de tiempo.
            logger.LogDebug(ex, "No se pudo anunciar el mensaje al lector de pantalla.");
        }
    }
}
