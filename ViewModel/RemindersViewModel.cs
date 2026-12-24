using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using StudyFlow.Dialogs;
using StudyFlow.Helpers;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>
/// ViewModel de <c>RemindersPage</c>: lista de recordatorios con su interruptor, borrado con confirmación y un
/// editor en la propia página (hora y días). Hasta <see cref="StudyReminderService.MaxReminders"/> recordatorios.
/// </summary>
public sealed class RemindersViewModel : BaseViewModel
{
    /// <summary>Ruta de detalle de Shell (se abre desde la tarjeta «Recordatorios» de Inicio).</summary>
    public const string Route = "recordatorios";
    public static string NotificationsDeniedMessage => AppResources.Reminders_NotificationsDenied;
    private static string GenericToggleError => AppResources.Reminders_ToggleError;
    private static string GenericSaveError => AppResources.Reminders_SaveError;
    private static string LimitMessage => StudyReminderService.LimitMessage;
    private static readonly TimeSpan DefaultTime = new(20, 0, 0);

    private readonly StudyReminderService _service;
    private readonly IDialogService _dialogs;
    private readonly IAppInfo _appInfo;
    private readonly ILogger<RemindersViewModel> _logger;
    private Task _lastToggle = Task.CompletedTask;
    private bool _loaded;
    private bool _reloadPending;
    private bool _canRemindOnTime = true;
    private bool _notificationsAllowed = true;
    // Un guardado o un interruptor fallaron por el permiso: la pista se muestra aunque no quede ninguno activo.
    private bool _permissionDenied;
    private bool _isEditorVisible;
    // Cambia cada vez que se abre o se cierra el editor: un guardado lento solo cierra el editor que lo lanzó.
    private int _editorVersion;
    private ReminderItem? _editing;
    private TimeSpan _editorTime = DefaultTime;
    private string? _editorError;

    public ObservableCollection<ReminderItem> Reminders { get; } = [];

    /// <summary>L M X J V S D, de lunes a domingo.</summary>
    public IReadOnlyList<ReminderDayOption> DayOptions { get; }

    public override bool IsEmpty => _loaded && Reminders.Count == 0;
    /// <summary>El estado vacío se oculta mientras se crea el primero.</summary>
    public bool ShowEmpty => ShowEmptyState && !IsEditorVisible;

    public bool CanAdd => _loaded && Reminders.Count < StudyReminderService.MaxReminders;
    public bool ShowAddButton => _loaded && !IsEditorVisible;
    public bool ShowLimitHint => ShowAddButton && !CanAdd;
    public string LimitHint => string.Format(CultureInfo.CurrentCulture, AppResources.Reminders_LimitHint, StudyReminderService.MaxReminders);

    /// <summary>
    /// Notificaciones desactivadas en el sistema con algún recordatorio activo (o tras un intento fallido por el permiso).
    /// Tiene prioridad sobre <see cref="ShowOnTimeHint"/>.
    /// </summary>
    public bool ShowNotificationsHint =>
        _service.IsSupported && !_notificationsAllowed && (_permissionDenied || Reminders.Any(r => r.IsEnabled));
    /// <summary>Android 12+ sin alarmas exactas y con algún recordatorio activo: los avisos pueden retrasarse.</summary>
    public bool ShowOnTimeHint =>
        _service.IsSupported && !_canRemindOnTime && !ShowNotificationsHint && Reminders.Any(r => r.IsEnabled);
    /// <summary>Windows: la lista se gestiona, pero los avisos solo llegan en Android e iOS.</summary>
    public bool ShowUnsupportedNote => !_service.IsSupported;

    public bool IsEditorVisible
    {
        get => _isEditorVisible;
        private set
        {
            if (!SetProperty(ref _isEditorVisible, value)) return;
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(ShowAddButton));
            OnPropertyChanged(nameof(ShowLimitHint));
        }
    }
    public string EditorTitle => _editing is null ? AppResources.Reminders_NewTitle : AppResources.Reminders_EditTitle;
    public TimeSpan EditorTime { get => _editorTime; set => SetProperty(ref _editorTime, value); }
    public string? EditorError
    {
        get => _editorError;
        private set { if (SetProperty(ref _editorError, value)) OnPropertyChanged(nameof(HasEditorError)); }
    }
    public bool HasEditorError => !string.IsNullOrEmpty(EditorError);

    public RelayCommand AddCommand { get; }
    public RelayCommand<ReminderItem> EditCommand { get; }
    public AsyncRelayCommand<ReminderItem> DeleteCommand { get; }
    public RelayCommand<ReminderDayOption> ToggleDayCommand { get; }
    /// <summary>Atajos del editor: todos los días, de lunes a viernes o fines de semana.</summary>
    public RelayCommand<ReminderDays> SetDaysCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand RequestOnTimeCommand { get; }
    /// <summary>Abre los ajustes de la app en el sistema (para activar las notificaciones).</summary>
    public RelayCommand OpenSettingsCommand { get; }

    public RemindersViewModel(StudyReminderService service, IDialogService dialogs, IAppInfo appInfo, ILogger<RemindersViewModel> logger)
    {
        _service = service;
        _dialogs = dialogs;
        _appInfo = appInfo;
        _logger = logger;
        Reminders.CollectionChanged += (_, _) => OnRemindersChanged();
        AddCommand = new RelayCommand(() => OpenEditor(null), () => CanAdd);
        EditCommand = new RelayCommand<ReminderItem>(item => { if (item is not null) OpenEditor(item); });
        DeleteCommand = new AsyncRelayCommand<ReminderItem>(DeleteAsync, OnUnexpectedErrorAsync);
        ToggleDayCommand = new RelayCommand<ReminderDayOption>(option =>
        {
            if (option is null) return;
            option.IsSelected = !option.IsSelected;
            EditorError = null;
        });
        SetDaysCommand = new RelayCommand<ReminderDays>(days =>
        {
            SelectDays(days);
            EditorError = null;
        });
        SaveCommand = new AsyncRelayCommand(SaveAsync, OnUnexpectedErrorAsync);
        CancelCommand = new RelayCommand(CloseEditor);
        RequestOnTimeCommand = new AsyncRelayCommand(_service.RequestOnTimeRemindersAsync, OnUnexpectedErrorAsync);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        // Iniciales de los recursos (L M X J V S D) y nombre del día de la cultura actual con mayúscula inicial.
        var initials = AppResources.Progress_DayInitials.Split(',');
        DayOptions =
        [
            .. new[]
            {
                ReminderDays.Monday, ReminderDays.Tuesday, ReminderDays.Wednesday, ReminderDays.Thursday,
                ReminderDays.Friday, ReminderDays.Saturday, ReminderDays.Sunday
            }.Select((day, i) => new ReminderDayOption(day, initials[i], CapitalizedDayName((DayOfWeek)((i + 1) % 7)), ToggleDayCommand))
        ];
    }

    public async Task InitializeAsync()
    {
        // Se escucha al servicio mientras la página está visible: avisa al volver de Ajustes con el permiso cambiado.
        _service.CanRemindOnTimeChanged -= OnCanRemindOnTimeChanged;
        _service.CanRemindOnTimeChanged += OnCanRemindOnTimeChanged;
        _canRemindOnTime = _service.CanRemindOnTime;
        await Task.WhenAll(LoadAsync(), RefreshNotificationsAsync());
    }

    /// <summary>Deja de escuchar al servicio (Singleton) al salir de la página.</summary>
    public void Suspend() => _service.CanRemindOnTimeChanged -= OnCanRemindOnTimeChanged;

    /// <summary>
    /// Al volver a primer plano con la página abierta (p. ej. desde Ajustes): vuelve a leer los permisos. El servicio
    /// no avisa de los cambios del permiso de notificaciones, así que la página reenvía <c>Window.Resumed</c>.
    /// </summary>
    public async Task RefreshPermissionsAsync()
    {
        _canRemindOnTime = _service.CanRemindOnTime;
        await RefreshNotificationsAsync();
    }

    /// <summary>Espera a que terminen los cambios de interruptor pendientes.</summary>
    internal Task WhenToggledAsync() => _lastToggle;

    private void SelectDays(ReminderDays days)
    {
        foreach (var option in DayOptions) option.IsSelected = (days & option.Day) != ReminderDays.None;
    }

    private ReminderDays SelectedDays =>
        DayOptions.Where(o => o.IsSelected).Aggregate(ReminderDays.None, (days, o) => days | o.Day);

    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            // Un guardado o borrado que termina durante otra carga no se pierde: se recarga al acabar.
            _reloadPending = true;
            return;
        }
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var reminders = await _service.GetRemindersAsync();
            Reminders.Clear();
            foreach (var reminder in reminders) Reminders.Add(new ReminderItem(reminder, OnItemToggled));
            _loaded = true;
            // Si el que se editaba ya no existe (p. ej. se borró), el editor se cierra.
            if (_editing is { } editing)
            {
                var current = Reminders.FirstOrDefault(r => r.Id == editing.Id);
                if (current is null) CloseEditor();
                else _editing = current;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudieron cargar los recordatorios.");
            ErrorMessage = AppResources.Reminders_LoadError;
        }
        finally
        {
            IsBusy = false;
            OnRemindersChanged();
        }
        if (_reloadPending)
        {
            _reloadPending = false;
            await LoadAsync();
        }
    }

    private async Task RefreshNotificationsAsync()
    {
        try
        {
            _notificationsAllowed = await _service.AreNotificationsAllowedAsync();
            if (_notificationsAllowed) _permissionDenied = false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo comprobar el permiso de notificaciones.");
        }
        NotifyHintsChanged();
    }

    private void OpenEditor(ReminderItem? item)
    {
        if (item is null && !CanAdd) return;
        _editorVersion++;
        _editing = item;
        EditorTime = item?.Reminder.Time ?? DefaultTime;
        SelectDays(item?.Reminder.Days ?? ReminderDays.All);
        EditorError = null;
        OnPropertyChanged(nameof(EditorTitle));
        IsEditorVisible = true;
    }

    private void CloseEditor()
    {
        _editorVersion++;
        _editing = null;
        EditorError = null;
        IsEditorVisible = false;
        OnPropertyChanged(nameof(EditorTitle));
    }

    private async Task SaveAsync()
    {
        var days = SelectedDays;
        if (days == ReminderDays.None)
        {
            EditorError = AppResources.Reminders_PickDay;
            return;
        }

        var version = _editorVersion;
        // Guardar deja el recordatorio activo, como en un despertador: quien lo configura quiere que suene.
        var reminder = new StudyReminder { Time = EditorTime, Days = days, IsEnabled = true };
        if (_editing is not null)
        {
            reminder.Id = _editing.Id;
            reminder.CreatedAtUtc = _editing.Reminder.CreatedAtUtc;
        }

        EditorError = null;
        string? error = null;
        try
        {
            // Un cambio de interruptor pendiente va antes: si no, podría pisar lo que se guarda ahora.
            await _lastToggle;
            await _service.SaveAsync(reminder);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo guardar el recordatorio.");
            error = await DescribeErrorAsync(ex, GenericSaveError);
        }

        // Si mientras tanto se cerró o se abrió otro editor, no se toca: el resultado se ve en la lista.
        if (version == _editorVersion)
        {
            if (error is null) CloseEditor();
            else EditorError = error;
        }
        if (error is not null) return;
        // Guardar puede haber pedido el permiso de notificaciones: se vuelve a leer para no dejar un aviso obsoleto.
        await RefreshNotificationsAsync();
        await LoadAsync();
    }

    private async Task DeleteAsync(ReminderItem? item)
    {
        if (item is null) return;
        var culture = CultureInfo.CurrentCulture;
        // En español los días van en minúscula dentro de la frase («de lunes a viernes»); en inglés, tal cual.
        var days = culture.TwoLetterISOLanguageName == "es" ? item.DaysLabel.ToLower(culture) : item.DaysLabel;
        var confirmed = await _dialogs.ConfirmAsync(AppResources.Reminders_DeleteTitle,
            string.Format(culture, AppResources.Reminders_DeleteMessage, item.TimeLabel, days), AppResources.Reminders_Delete);
        if (!confirmed) return;

        ErrorMessage = null;
        try
        {
            await _lastToggle;
            await _service.DeleteAsync(item.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudo borrar el recordatorio.");
            ErrorMessage = AppResources.Reminders_DeleteError;
            return;
        }
        await LoadAsync();
    }

    // Los cambios se encadenan para que dos toques rápidos no programen los avisos a la vez y se apliquen en orden.
    private void OnItemToggled(ReminderItem item, bool enabled)
    {
        NotifyHintsChanged();
        _lastToggle = ToggleAfterAsync(_lastToggle, item, enabled);
    }

    private async Task ToggleAfterAsync(Task previous, ReminderItem item, bool enabled)
    {
        await previous;
        // Sale del setter antes de guardar: si falla al instante, revertir el Switch no interfiere con su binding.
        await Task.Yield();
        try
        {
            await _service.SetEnabledAsync(item.Id, enabled);
            item.Reminder.IsEnabled = enabled;
            ErrorMessage = null;
            // Activarlo también puede haber pedido el permiso de notificaciones.
            await RefreshNotificationsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo cambiar el recordatorio.");
            // Solo se revierte si nadie lo ha vuelto a cambiar mientras tanto.
            if (item.IsEnabled == enabled) item.RevertEnabled(item.Reminder.IsEnabled);
            ErrorMessage = await DescribeErrorAsync(ex, GenericToggleError);
        }
        NotifyHintsChanged();
    }

    /// <summary>
    /// Solo se muestran los motivos conocidos (límite y permiso de notificaciones); cualquier otro error, con
    /// <paramref name="generic"/>. El permiso se comprueba en el sistema en vez de fiarse del texto de la excepción.
    /// </summary>
    private async Task<string> DescribeErrorAsync(Exception ex, string generic)
    {
        if (ex is not InvalidOperationException) return generic;
        if (ex.Message == LimitMessage) return LimitMessage;
        await RefreshNotificationsAsync();
        if (_notificationsAllowed) return generic;
        _permissionDenied = true;
        NotifyHintsChanged();
        return NotificationsDeniedMessage;
    }

    private void OpenSettings()
    {
        try
        {
            _appInfo.ShowSettingsUI();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No se pudieron abrir los ajustes de la app.");
            ErrorMessage = AppResources.Reminders_SettingsError;
        }
    }

    // Se lanza en el hilo principal (Window.Resumed) cuando cambia el permiso de alarmas exactas.
    private async void OnCanRemindOnTimeChanged(object? sender, EventArgs e)
    {
        _canRemindOnTime = _service.CanRemindOnTime;
        // RefreshNotificationsAsync no lanza.
        await RefreshNotificationsAsync();
    }

    private void OnRemindersChanged()
    {
        NotifyEmptyChanged();
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(ShowAddButton));
        OnPropertyChanged(nameof(ShowLimitHint));
        NotifyHintsChanged();
        AddCommand.NotifyCanExecuteChanged();
    }

    private void NotifyHintsChanged()
    {
        OnPropertyChanged(nameof(ShowNotificationsHint));
        OnPropertyChanged(nameof(ShowOnTimeHint));
    }

    private Task OnUnexpectedErrorAsync(Exception ex)
    {
        _logger.LogError(ex, "Error inesperado en Recordatorios.");
        ErrorMessage = AppResources.Common_UnexpectedError;
        return Task.CompletedTask;
    }

    private static string CapitalizedDayName(DayOfWeek day)
    {
        var culture = CultureInfo.CurrentCulture;
        var name = culture.DateTimeFormat.GetDayName(day);
        return name.Length == 0 ? name : char.ToUpper(name[0], culture) + name[1..];
    }
}
