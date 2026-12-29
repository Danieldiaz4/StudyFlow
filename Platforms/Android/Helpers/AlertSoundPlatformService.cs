using Android.Media;
using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;

namespace StudyFlow.Platforms.Android.Helpers;

/// <summary>
/// Tonos de aviso con <see cref="MediaPlayer"/>, con el volumen de notificaciones (en silencio no suenan, como la
/// notificación del sistema). Hay como mucho un reproductor: se libera al terminar, al fallar o al empezar otro tono.
/// </summary>
public sealed class AlertSoundPlatformService(ILogger<AlertSoundPlatformService> logger) : IAlertSoundPlatformService
{
    private readonly Lock _sync = new();
    private MediaPlayer? _current;

    public bool PlaysInBackground => false;

    public Task PlayAsync(string fileName, double volume) => Task.Run(() =>
    {
        var assets = global::Android.App.Application.Context.Assets
            ?? throw new InvalidOperationException("No se pudo acceder a los recursos de la app.");
        // Los .wav van sin comprimir en el paquete, así que se abren sin copiarlos.
        using var file = assets.OpenFd(fileName);
        var player = new MediaPlayer();
        try
        {
            using var builder = new AudioAttributes.Builder();
            builder.SetUsage(AudioUsageKind.NotificationEvent);
            builder.SetContentType(AudioContentType.Sonification);
            player.SetAudioAttributes(builder.Build());
            player.SetDataSource(file.FileDescriptor, file.StartOffset, file.Length);
            player.SetVolume((float)volume, (float)volume);
            player.Completion += (_, _) => Release(player);
            player.Error += (_, args) =>
            {
                logger.LogWarning("No se pudo reproducir el tono: {Error} {Extra}", args.What, args.Extra);
                args.Handled = true;
                Release(player);
            };
            player.Prepare();
        }
        catch
        {
            player.Release();
            throw;
        }
        lock (_sync)
        {
            _current?.Release();
            _current = player;
            player.Start();
        }
    });

    private void Release(MediaPlayer player)
    {
        lock (_sync)
        {
            // Si ya empezó otro tono, este se liberó entonces.
            if (!ReferenceEquals(_current, player)) return;
            _current = null;
            player.Release();
        }
    }
}
