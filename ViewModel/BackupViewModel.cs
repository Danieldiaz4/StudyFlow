using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>BackupPage</c> («Tus datos»): exportar a CSV, crear una copia de seguridad y restaurar una copia.
/// Las operaciones no se solapan: mientras una está en marcha (<see cref="BaseViewModel.IsBusy"/>) los tres comandos
/// quedan deshabilitados. Los fallos conocidos (<see cref="BackupException"/>) se muestran en una alerta.
/// </summary>
public sealed class BackupViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Tus datos» de Inicio).</summary>
    public const string Route = "tus-datos";

    public static string ExportTitle => AppResources.Backup_ExportTitle;
    public static string BackupTitle => AppResources.Backup_BackupTitle;
    public static string RestoreTitle => AppResources.Backup_RestoreTitle;
    public static string NoDataTitle => AppResources.Backup_NoDataTitle;
    public static string NoDataMessage => AppResources.Backup_NoDataMessage;
    public static string ConfirmRestoreTitle => AppResources.Backup_ConfirmRestoreTitle;
    public static string ConfirmRestoreAccept => AppResources.Backup_ConfirmRestoreAccept;
    public static string RestoredTitle => AppResources.Backup_RestoredTitle;
    public static string RestoredMessage => AppResources.Backup_RestoredMessage;
    public static string UnexpectedErrorMessage => AppResources.Common_UnexpectedError;
    /// <summary>Solo Windows («Guardar como»): en Android e iOS la hoja de compartir ya confirma la acción.</summary>
    public static string ExportSavedTitle => AppResources.Backup_ExportSavedTitle;
    public static string BackupSavedTitle => AppResources.Backup_BackupSavedTitle;
    private const int MaxShownPathLength = 40;

    private readonly DataBackupService _backup;
    private readonly IDialogService _dialogs;
    private readonly ILogger<BackupViewModel> _logger;
    private bool _canRestore = true;
    private string _restoreHintText = DataBackupService.SessionInProgressMessage;

    /// <summary>No hay una sesión iniciada (restaurar la borraría). Se actualiza en <see cref="InitializeAsync"/>.</summary>
    public bool CanRestore
    {
        get => _canRestore;
        private set
        {
            if (!SetProperty(ref _canRestore, value)) return;
            OnPropertyChanged(nameof(ShowRestoreHint));
            RestoreCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Muestra <see cref="RestoreHintText"/> bajo el botón Restaurar.</summary>
    public bool ShowRestoreHint => !CanRestore;

    /// <summary>«Termina la sesión en curso…» o «Sal de la sala antes de restaurar.».</summary>
    public string RestoreHintText
    {
        get => _restoreHintText;
        private set => SetProperty(ref _restoreHintText, value);
    }

    public AsyncRelayCommand ExportCommand { get; }
    public AsyncRelayCommand BackupCommand { get; }
    public AsyncRelayCommand RestoreCommand { get; }

    public BackupViewModel(DataBackupService backup, IDialogService dialogs, ILogger<BackupViewModel> logger)
    {
        _backup = backup;
        _dialogs = dialogs;
        _logger = logger;
        ExportCommand = new AsyncRelayCommand(() => RunAsync(ExportTitle, ExportAsync), OnUnexpectedErrorAsync, () => !IsBusy);
        BackupCommand = new AsyncRelayCommand(() => RunAsync(BackupTitle, CreateBackupAsync), OnUnexpectedErrorAsync, () => !IsBusy);
        RestoreCommand = new AsyncRelayCommand(() => RunAsync(RestoreTitle, RestoreAsync), OnUnexpectedErrorAsync, () => !IsBusy && CanRestore);
    }

    /// <summary>Al aparecer la página: la sesión puede haberse iniciado o terminado desde otra pantalla.</summary>
    public Task InitializeAsync()
    {
        RefreshCanRestore();
        return Task.CompletedTask;
    }

    /// <summary>
    /// «La copia «archivo» tiene 3 temas, 12 objetivos y 40 sesiones. Tus datos actuales se sustituirán y no se
    /// podrán recuperar.»
    /// </summary>
    internal static string BuildRestoreMessage(PickedBackup backup) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Backup_RestoreMessage, backup.FileName, DescribeContents(backup.Info));

    /// <summary>«1 tema, 0 objetivos y 1 sesión».</summary>
    internal static string DescribeContents(BackupInfo info) =>
        string.Format(CultureInfo.CurrentCulture, AppResources.Backup_ContentsList,
            Count(info.TopicCount, AppResources.Backup_TopicCount_One, AppResources.Backup_TopicCount_Other),
            Count(info.GoalCount, AppResources.Backup_GoalCount_One, AppResources.Backup_GoalCount_Other),
            Count(info.SessionCount, AppResources.Backup_SessionCount_One, AppResources.Backup_SessionCount_Other));

    private static string Count(int count, string singular, string plural) =>
        string.Format(CultureInfo.CurrentCulture, count == 1 ? singular : plural, count);

    private static string Quoted(string text) => string.Format(CultureInfo.CurrentCulture, AppResources.Backup_Quoted, text);

    /// <summary>
    /// Marca la pantalla como ocupada, deshabilita los comandos y muestra en una alerta con <paramref name="title"/> los
    /// errores conocidos. Una cancelación no muestra nada; cualquier otro error llega al <c>onError</c> del comando.
    /// </summary>
    private async Task RunAsync(string title, Func<Task> operation)
    {
        if (IsBusy) return;
        SetBusy(true);
        ErrorMessage = null;
        try
        {
            await operation();
        }
        catch (BackupException ex)
        {
            await _dialogs.ShowAlertAsync(title, ex.Message);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Se canceló la operación «{Operation}».", title);
        }
        finally
        {
            RefreshCanRestore();
            SetBusy(false);
        }
    }

    // Shared: la hoja del sistema ya es la respuesta. Cancelled: el usuario cerró el diálogo. En ambos, nada.
    private async Task ExportAsync()
    {
        var result = await _backup.ExportCsvAsync();
        if (result.Outcome == ExportOutcome.NoData)
            await _dialogs.ShowAlertAsync(NoDataTitle, NoDataMessage);
        else if (result.Outcome == ExportOutcome.Saved)
            await _dialogs.ShowAlertAsync(ExportSavedTitle,
                string.Format(CultureInfo.CurrentCulture, AppResources.Backup_ExportSavedMessage, DescribeFolder(result.Location)));
    }

    private async Task CreateBackupAsync()
    {
        var result = await _backup.CreateBackupAsync();
        if (result.Outcome == ExportOutcome.Saved)
            await _dialogs.ShowAlertAsync(BackupSavedTitle,
                string.Format(CultureInfo.CurrentCulture, AppResources.Backup_BackupSavedMessage, DescribeFile(result.Location)));
    }

    /// <summary>Nombre del archivo guardado, entre comillas latinas («studyflow-copia-….db3»).</summary>
    internal static string DescribeFile(string? path) =>
        string.IsNullOrWhiteSpace(path) ? AppResources.Backup_ChosenFile : Quoted(Path.GetFileName(path.TrimEnd('\\', '/')));

    /// <summary>
    /// Carpeta donde se guardaron los CSV: la ruta entera si es corta (p. ej. «C:\Users\Ana\Documents»); si no, solo
    /// el nombre de la carpeta, para que la alerta se lea de un vistazo.
    /// </summary>
    internal static string DescribeFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return AppResources.Backup_ChosenFolder;
        if (path.Length <= MaxShownPathLength) return Quoted(path);
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return Quoted(string.IsNullOrEmpty(name) ? path : name);
    }

    private async Task RestoreAsync()
    {
        // Antes de elegir el archivo: con una sesión o una sala en curso no se llegaría a restaurar.
        if (_backup.RestoreBlockedMessage is { } blocked)
        {
            await _dialogs.ShowAlertAsync(RestoreTitle, blocked);
            return;
        }
        var picked = await _backup.PickBackupAsync();
        if (picked is null) return;

        // La copia temporal se consume siempre: con RestoreAsync o, si no se llega a restaurar, descartándola.
        var handedOver = false;
        try
        {
            if (!await _dialogs.ConfirmAsync(ConfirmRestoreTitle, BuildRestoreMessage(picked), ConfirmRestoreAccept)) return;
            handedOver = true;
            await _backup.RestoreAsync(picked);
        }
        finally
        {
            if (!handedOver) _backup.DiscardPickedBackup(picked);
        }
        await _dialogs.ShowAlertAsync(RestoredTitle, RestoredMessage);
    }

    private void RefreshCanRestore()
    {
        if (_backup.RestoreBlockedMessage is { } blocked) RestoreHintText = blocked;
        CanRestore = _backup.CanRestore;
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        ExportCommand.NotifyCanExecuteChanged();
        BackupCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en Tus datos.");
        ErrorMessage = UnexpectedErrorMessage;
        return Task.CompletedTask;
    }
}
