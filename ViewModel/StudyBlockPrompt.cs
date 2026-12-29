using System.Globalization;
using StudyFlow.Dialogs;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Diálogos para planificar un bloque, comunes a la semana de Hoy y a Plan: qué objetivo, qué día y cuántos minutos.</summary>
public static class StudyBlockPrompt
{
    private static readonly int[] MinuteOptions = [25, 50, 90];
    private const int DefaultOtherMinutes = 60;

    /// <summary>Pide el objetivo. Con uno solo no pregunta.</summary>
    public static async Task<StudyGoal?> AskGoalAsync(IDialogService dialogs, string title,
        IReadOnlyList<StudyGoal> goals, IReadOnlyDictionary<string, string> topics)
    {
        if (goals.Count <= 1) return goals.FirstOrDefault();
        // La hoja devuelve el texto elegido: dos objetivos con el mismo título y tema se distinguen con un número.
        var options = new Dictionary<string, StudyGoal>(goals.Count);
        foreach (var goal in goals)
        {
            var label = goal.Title + AppResources.Common_Separator + topics.GetValueOrDefault(goal.TopicId, string.Empty);
            var unique = label;
            for (var i = 2; !options.TryAdd(unique, goal); i++) unique = $"{label} ({i})";
        }
        var choice = await dialogs.ChooseAsync(title, AppResources.Common_Cancel, null, [.. options.Keys]);
        return choice is null ? null : options.GetValueOrDefault(choice);
    }

    /// <summary>Pide un día de <paramref name="today"/> a <paramref name="last"/>, sin <paramref name="except"/>.</summary>
    public static async Task<DateTime?> AskDayAsync(IDialogService dialogs, string title, DateTime today, DateTime last, DateTime? except = null)
    {
        var options = Enumerable.Range(0, (last - today).Days + 1)
            .Select(offset => today.AddDays(offset))
            .Where(day => day != except)
            .ToDictionary(day => DayOption(day, today));
        var choice = await dialogs.ChooseAsync(title, AppResources.Common_Cancel, null, [.. options.Keys]);
        return choice is not null && options.TryGetValue(choice, out var chosen) ? chosen : null;
    }

    /// <summary>Pide los minutos (25, 50, 90 u otros). Nulo si se cancela o no valen, tras avisar.</summary>
    public static async Task<int?> AskMinutesAsync(IDialogService dialogs, string title, int? current = null)
    {
        var culture = CultureInfo.CurrentCulture;
        var options = MinuteOptions.ToDictionary(m => string.Format(culture, AppResources.StudyStats_DurationMinutes, m));
        var other = AppResources.Session_OtherDuration;
        var choice = await dialogs.ChooseAsync(title, AppResources.Common_Cancel, null, [.. options.Keys, other]);
        if (choice is null) return null;
        if (options.TryGetValue(choice, out var preset)) return preset;

        var text = await dialogs.PromptAsync(title,
            string.Format(culture, AppResources.Session_PromptRange, AppResources.WeekPlan_MinutesMessage, StudyBlock.MaxMinutes),
            (current ?? DefaultOtherMinutes).ToString(culture), keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (int.TryParse(text.Trim(), out var minutes) && minutes is >= 1 and <= StudyBlock.MaxMinutes) return minutes;
        await dialogs.ShowAlertAsync(AppResources.StudyPlan_CheckDataTitle,
            string.Format(culture, AppResources.Session_DurationRange, AppResources.WeekPlan_MinutesSubject, StudyBlock.MaxMinutes));
        return null;
    }

    /// <summary>Guarda el bloque y avisa si el día está completo. Devuelve si se guardó.</summary>
    public static async Task<bool> SaveAsync(IDialogService dialogs, WeekPlanService plan, string goalId, DateTime day, int minutes)
    {
        // Con los diálogos abiertos pudo cambiar el día.
        if (day < plan.Today) day = plan.Today;
        if (await plan.AddAsync(goalId, day, minutes)) return true;
        await dialogs.ShowAlertAsync(AppResources.WeekPlan_DayFullTitle,
            string.Format(CultureInfo.CurrentCulture, AppResources.WeekPlan_DayFullMessage, StudyBlock.MaxPerDay));
        return false;
    }

    /// <summary>«Miércoles, 30 de diciembre».</summary>
    internal static string LongDay(DateTime day) => Capitalize(day.ToString(AppResources.Common_DateWeekdayFormat, CultureInfo.CurrentCulture));

    internal static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    // «Hoy · Martes, 29 de diciembre».
    private static string DayOption(DateTime day, DateTime today) => (day - today).Days switch
    {
        0 => AppResources.Shell_Today + AppResources.Common_Separator + LongDay(day),
        1 => AppResources.WeekPlan_Tomorrow + AppResources.Common_Separator + LongDay(day),
        _ => LongDay(day)
    };
}
