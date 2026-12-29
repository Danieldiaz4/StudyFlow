using StudyFlow.Models;

namespace StudyFlow.Services;

/// <summary>Último modo elegido (Libre/Pomodoro), duración en Libre y de los bloques, guardados en <see cref="IPreferences"/>.</summary>
public sealed class PomodoroSettingsService(IPreferences preferences)
{
    public const string ModeKey = "session_mode";
    public const string StudyMinutesKey = "pomodoro_study_minutes";
    public const string BreakMinutesKey = "pomodoro_break_minutes";
    public const string FreeMinutesKey = "session_free_minutes";

    public SessionMode Mode =>
        preferences.Get(ModeKey, (int)SessionMode.Libre) == (int)SessionMode.Pomodoro ? SessionMode.Pomodoro : SessionMode.Libre;

    /// <summary>Bloques guardados; si los valores no son válidos, los de por defecto (25/5).</summary>
    public PomodoroPlan Plan
    {
        get
        {
            var study = preferences.Get(StudyMinutesKey, PomodoroPlan.DefaultStudyMinutes);
            var rest = preferences.Get(BreakMinutesKey, PomodoroPlan.DefaultBreakMinutes);
            return PomodoroPlan.IsValid(study, rest) ? new PomodoroPlan(study, rest) : PomodoroPlan.Default;
        }
    }

    /// <summary>Última duración elegida en modo Libre, en minutos; 0 (por defecto o si no es válida) = sin límite.</summary>
    public int FreeMinutes =>
        preferences.Get(FreeMinutesKey, 0) is >= 1 and <= StudySessionService.MaxFreeMinutes and var minutes ? minutes : 0;

    public void SaveFreeMinutes(int minutes) => preferences.Set(FreeMinutesKey, minutes);

    public void SaveMode(SessionMode mode) => preferences.Set(ModeKey, (int)mode);

    /// <exception cref="ArgumentOutOfRangeException">Si algún bloque está fuera de rango.</exception>
    public PomodoroPlan SavePlan(int studyMinutes, int breakMinutes)
    {
        if (studyMinutes is < 1 or > PomodoroPlan.MaxStudyMinutes)
            throw new ArgumentOutOfRangeException(nameof(studyMinutes), studyMinutes,
                $"El bloque de estudio debe durar entre 1 y {PomodoroPlan.MaxStudyMinutes} minutos.");
        if (breakMinutes is < 1 or > PomodoroPlan.MaxBreakMinutes)
            throw new ArgumentOutOfRangeException(nameof(breakMinutes), breakMinutes,
                $"El descanso debe durar entre 1 y {PomodoroPlan.MaxBreakMinutes} minutos.");
        preferences.Set(StudyMinutesKey, studyMinutes);
        preferences.Set(BreakMinutesKey, breakMinutes);
        return new PomodoroPlan(studyMinutes, breakMinutes);
    }
}
