using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace StudyFlow.Helpers;

/// <summary>Archivo generado en la caché que se entrega al usuario.</summary>
/// <param name="FullPath">Ruta del archivo; su nombre es el que se propone al guardarlo.</param>
/// <param name="ContentType">Tipo MIME (p. ej. <c>text/csv</c>).</param>
public sealed record ExportFile(string FullPath, string ContentType);

public enum FileDeliveryOutcome
{
    /// <summary>Se abrió el menú de compartir (no se sabe qué hizo después el usuario).</summary>
    Shared,
    /// <summary>Se guardó en la ubicación elegida por el usuario.</summary>
    Saved,
    /// <summary>El usuario cerró el diálogo sin guardar.</summary>
    Cancelled
}

/// <param name="Location">Con <see cref="FileDeliveryOutcome.Saved"/>: ruta del archivo o carpeta donde se guardó.</param>
public sealed record FileDeliveryResult(FileDeliveryOutcome Outcome, string? Location = null);

/// <summary>
/// Entrega al usuario archivos generados por la app: en Android e iOS con el menú de compartir y en Windows con un
/// diálogo «Guardar como» (el panel Compartir de Windows no permite guardar en archivo). Llamar desde el hilo principal.
/// </summary>
public interface IFileExportPlatformService
{
    /// <summary>Entrega un archivo.</summary>
    /// <param name="title">Título del menú de compartir.</param>
    /// <param name="fileTypeDescription">Nombre del tipo en el diálogo de guardar (p. ej. «Copia de StudyFlow»).</param>
    Task<FileDeliveryResult> DeliverFileAsync(string title, ExportFile file, string fileTypeDescription);

    /// <summary>Entrega varios archivos a la vez (en Windows, en una carpeta elegida, sin sobrescribir).</summary>
    Task<FileDeliveryResult> DeliverFilesAsync(string title, IReadOnlyList<ExportFile> files);
}

/// <summary>Implementación por defecto (Android, iOS, Mac Catalyst y tests): menú de compartir nativo.</summary>
public sealed class ShareFileExportService(IShare share) : IFileExportPlatformService
{
    private static readonly FileDeliveryResult SharedResult = new(FileDeliveryOutcome.Shared);

    public async Task<FileDeliveryResult> DeliverFileAsync(string title, ExportFile file, string fileTypeDescription)
    {
        ArgumentNullException.ThrowIfNull(file);
        await share.RequestAsync(new ShareFileRequest(title, new ShareFile(file.FullPath, file.ContentType)));
        return SharedResult;
    }

    public async Task<FileDeliveryResult> DeliverFilesAsync(string title, IReadOnlyList<ExportFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        await share.RequestAsync(new ShareMultipleFilesRequest(title, files.Select(f => new ShareFile(f.FullPath, f.ContentType))));
        return SharedResult;
    }
}
