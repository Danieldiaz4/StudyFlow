namespace StudyFlow.Services;

/// <summary>Cómo se ve lo planificado en Hoy (Windows): el mes o la semana. Se guarda en <see cref="IPreferences"/>.</summary>
public sealed class WeekPlanSettingsService(IPreferences preferences)
{
    public const string ShowsWeekKey = "today_shows_week";

    /// <summary>Sin elección, el calendario del mes.</summary>
    public bool ShowsWeek
    {
        get => preferences.Get(ShowsWeekKey, false);
        set => preferences.Set(ShowsWeekKey, value);
    }
}
