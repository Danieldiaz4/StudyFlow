using System.Globalization;
using System.Windows.Input;
using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.Models;

/// <summary>
/// Fila de presentación de un recordatorio en <c>RemindersPage</c>. El interruptor se enlaza a <see cref="IsEnabled"/>:
/// cada cambio hecho por la vista se notifica a <c>onToggled</c>; el ViewModel lo revierte con <see cref="RevertEnabled"/>.
/// </summary>
public sealed class ReminderItem(StudyReminder reminder, Action<ReminderItem, bool> onToggled) : ObservableObject
{
    private bool _isEnabled = reminder.IsEnabled;

    /// <summary>Recordatorio tal como está guardado (su <c>IsEnabled</c> se actualiza al confirmarse el cambio).</summary>
    public StudyReminder Reminder { get; } = reminder;
    public string Id => Reminder.Id;
    /// <summary>«08:00».</summary>
    public string TimeLabel => Reminder.Time.ToString(@"hh\:mm");
    /// <summary>«De lunes a viernes», «Lun, Mié, Vie»…</summary>
    public string DaysLabel => StudyReminderService.FormatDays(Reminder.Days);
    /// <summary>«de lunes a viernes», «lunes, miércoles y viernes»…</summary>
    public string DaysSpoken => StudyReminderService.FormatDaysSpoken(Reminder.Days);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (!SetProperty(ref _isEnabled, value)) return;
            OnPropertyChanged(nameof(Description));
            onToggled(this, value);
        }
    }

    /// <summary>«Recordatorio a las 08:00, de lunes a viernes, activado». Tocar la fila lo edita (va en el Hint).</summary>
    public string Description => string.Format(CultureInfo.CurrentCulture, AppResources.ReminderItem_Description,
        TimeLabel, DaysSpoken, IsEnabled ? AppResources.ReminderItem_On : AppResources.ReminderItem_Off);
    /// <summary>Incluye los días para distinguir dos recordatorios a la misma hora.</summary>
    public string SwitchDescription => string.Format(CultureInfo.CurrentCulture, AppResources.ReminderItem_SwitchDescription, TimeLabel, DaysSpoken);
    public string DeleteDescription => string.Format(CultureInfo.CurrentCulture, AppResources.ReminderItem_DeleteDescription, TimeLabel, DaysSpoken);

    /// <summary>Vuelve a un estado sin avisar al ViewModel (p. ej. si no se concedió el permiso de notificaciones).</summary>
    public void RevertEnabled(bool enabled)
    {
        if (!SetProperty(ref _isEnabled, enabled, nameof(IsEnabled))) return;
        OnPropertyChanged(nameof(Description));
    }
}

/// <summary>Botón de día del editor de recordatorios (L M X J V S D); el estilo <c>DayButton</c> se enlaza a él.</summary>
public sealed class ReminderDayOption(ReminderDays day, string letter, string name, ICommand toggleCommand) : ObservableObject
{
    private bool _isSelected;

    public ReminderDays Day { get; } = day;
    /// <summary>«L».</summary>
    public string Letter { get; } = letter;
    /// <summary>«Lunes».</summary>
    public string Name { get; } = name;
    /// <summary>Comando del ViewModel que cambia este día (recibe la opción como parámetro).</summary>
    public ICommand ToggleCommand { get; } = toggleCommand;

    public bool IsSelected
    {
        get => _isSelected;
        set { if (SetProperty(ref _isSelected, value)) OnPropertyChanged(nameof(Description)); }
    }

    /// <summary>«Lunes, seleccionado» / «Lunes».</summary>
    public string Description => IsSelected ? string.Format(CultureInfo.CurrentCulture, AppResources.ReminderItem_DaySelected, Name) : Name;
}
