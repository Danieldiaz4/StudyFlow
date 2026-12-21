using Microsoft.Extensions.Logging;
using StudyFlow.Helpers;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Provider;

namespace StudyFlow.Platforms.Windows.Helpers;

/// <summary>
/// Windows: el panel Compartir no ofrece «Guardar en archivo», así que se guarda con los selectores nativos de WinRT.
/// Un archivo → <see cref="FileSavePicker"/>. Varios → un solo <see cref="FolderPicker"/> y todos en esa carpeta (un
/// diálogo en vez de uno por archivo); si ya existe uno con el mismo nombre se crea «nombre (2).csv», sin sobrescribir.
/// </summary>
public sealed class SaveFileExportService(ILogger<SaveFileExportService> logger) : IFileExportPlatformService
{
    private static readonly FileDeliveryResult CancelledResult = new(FileDeliveryOutcome.Cancelled);

    public async Task<FileDeliveryResult> DeliverFileAsync(string title, ExportFile file, string fileTypeDescription)
    {
        ArgumentNullException.ThrowIfNull(file);
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(file.FullPath)
        };
        picker.FileTypeChoices.Add(fileTypeDescription, [Path.GetExtension(file.FullPath)]);
        InitializeWithMainWindow(picker);

        var target = await picker.PickSaveFileAsync();
        if (target is null) return CancelledResult;

        // Retiene las actualizaciones de proveedores en la nube (OneDrive…) hasta terminar de escribir.
        CachedFileManager.DeferUpdates(target);
        FileUpdateStatus status;
        try { await CopyToAsync(file.FullPath, target, truncate: true).ConfigureAwait(false); }
        finally { status = await CachedFileManager.CompleteUpdatesAsync(target); }
        if (status is not (FileUpdateStatus.Complete or FileUpdateStatus.CompleteAndRenamed))
            throw new IOException($"No se pudo guardar el archivo ({status}).");
        return new FileDeliveryResult(FileDeliveryOutcome.Saved, target.Path);
    }

    public async Task<FileDeliveryResult> DeliverFilesAsync(string title, IReadOnlyList<ExportFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        InitializeWithMainWindow(picker);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return CancelledResult;

        foreach (var file in files)
        {
            var target = await folder.CreateFileAsync(Path.GetFileName(file.FullPath), CreationCollisionOption.GenerateUniqueName);
            await CopyToAsync(file.FullPath, target, truncate: false).ConfigureAwait(false);
            // Solo el nombre: la ruta completa incluye el nombre de la cuenta de Windows.
            logger.LogInformation("Exportado {File}.", target.Name);
        }
        return new FileDeliveryResult(FileDeliveryOutcome.Saved, folder.Path);
    }

    private static async Task CopyToAsync(string sourcePath, StorageFile target, bool truncate)
    {
        await using var input = File.OpenRead(sourcePath);
        await using var output = await target.OpenStreamForWriteAsync().ConfigureAwait(false);
        if (truncate) output.SetLength(0);
        await input.CopyToAsync(output).ConfigureAwait(false);
    }

    /// <summary>
    /// Los selectores de WinRT en una app WinUI sin empaquetar necesitan el HWND de la ventana que los abre.
    /// </summary>
    /// <exception cref="InvalidOperationException">No hay ninguna ventana abierta.</exception>
    private static void InitializeWithMainWindow(object picker)
    {
        var window = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window
            ?? throw new InvalidOperationException("No hay ninguna ventana abierta para mostrar el diálogo de guardar.");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
    }
}
