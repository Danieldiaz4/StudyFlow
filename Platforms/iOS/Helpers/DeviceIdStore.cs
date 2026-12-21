using Foundation;
using StudyFlow.Helpers;

namespace StudyFlow.Platforms.iOS.Helpers;

/// <summary>
/// <see cref="IDeviceIdStore"/> en un archivo de <c>Library/Application Support</c> marcado con
/// <see cref="NSUrl.IsExcludedFromBackupKey"/>: no entra en la copia de iCloud ni del ordenador, así que un iPhone
/// restaurado desde otro genera su propio id. <c>NSUserDefaults</c> (lo que usa <c>Preferences</c>) sí se copia.
/// <para>
/// Un archivo sin la exclusión no se conserva nunca: si no se puede marcar, se borra y el id no queda guardado (quien
/// llama usa uno temporal y lo vuelve a intentar en la siguiente ejecución). La lectura vuelve a aplicar la marca por si la
/// app se cerró entre la escritura y la exclusión.
/// </para>
/// </summary>
public sealed class DeviceIdStore : IDeviceIdStore
{
    private const string FileName = "studyflow.device-id";

    public string? Read()
    {
        var path = GetPath();
        if (!File.Exists(path)) return null;
        ExcludeFromBackupOrDelete(path);
        return File.ReadAllText(path).Trim();
    }

    public void Write(string value)
    {
        var path = GetPath();
        File.WriteAllText(path, value);
        ExcludeFromBackupOrDelete(path);
    }

    /// <summary>Marca el archivo como excluido de las copias; si falla, lo borra y lanza <see cref="IOException"/>.</summary>
    private static void ExcludeFromBackupOrDelete(string path)
    {
        using var url = NSUrl.FromFilename(path);
        if (url.SetResource(NSUrl.IsExcludedFromBackupKey, NSNumber.FromBoolean(true), out var error)) return;
        File.Delete(path);
        throw new IOException($"No se pudo excluir el identificador del dispositivo de las copias: {error?.LocalizedDescription}");
    }

    private static string GetPath()
    {
        var urls = NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.ApplicationSupportDirectory, NSSearchPathDomain.User);
        var directory = urls.Length > 0 && urls[0].Path is { Length: > 0 } support
            ? support
            : throw new IOException("No se encontró la carpeta Application Support.");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, FileName);
    }
}
