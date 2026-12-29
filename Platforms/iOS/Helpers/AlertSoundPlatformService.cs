using AVFoundation;
using Foundation;
using StudyFlow.Helpers;

namespace StudyFlow.Platforms.iOS.Helpers;

/// <summary>
/// Tonos de aviso con <see cref="AVAudioPlayer"/> y la categoría Ambient: se mezclan con la música de otras apps y respetan
/// el modo silencio. Hay como mucho un reproductor: se libera al terminar o al empezar otro tono.
/// </summary>
public sealed class AlertSoundPlatformService : IAlertSoundPlatformService
{
    private AVAudioPlayer? _current;

    public bool PlaysInBackground => false;

    public Task PlayAsync(string fileName, double volume) => MainThread.InvokeOnMainThreadAsync(() =>
    {
        var error = AVAudioSession.SharedInstance().SetCategory(AVAudioSessionCategory.Ambient);
        if (error is not null) throw new NSErrorException(error);
        using var url = NSUrl.CreateFileUrl(Path.Combine(NSBundle.MainBundle.BundlePath, fileName), null);
        var player = AVAudioPlayer.FromUrl(url, out error);
        if (player is null) throw error is null ? new InvalidOperationException("No se pudo abrir el tono.") : new NSErrorException(error);
        Release();
        _current = player;
        player.Volume = (float)volume;
        player.FinishedPlaying += OnFinished;
        if (player.Play()) return;
        Release();
        throw new InvalidOperationException("No se pudo reproducir el tono.");
    });

    private void OnFinished(object? sender, AVStatusEventArgs e)
    {
        if (ReferenceEquals(sender, _current)) Release();
    }

    private void Release()
    {
        if (_current is not { } player) return;
        _current = null;
        player.FinishedPlaying -= OnFinished;
        player.Stop();
        player.Dispose();
    }
}
