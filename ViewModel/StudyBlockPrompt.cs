using System.Globalization;
using StudyFlow.Data;
using StudyFlow.Dialogs;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;
using StudyFlow.Services;

namespace StudyFlow.ViewModel;

/// <summary>Diálogos para planificar un bloque, comunes a Hoy y a Plan: qué objetivo, qué día y cuántos minutos.</summary>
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

    /// <summary>
    /// Pide un día de <paramref name="today"/> a <paramref name="last"/>, sin <paramref name="except"/>. La lista llega hasta el
    /// domingo de la semana que viene; «Más adelante» pregunta primero la semana, para que ninguna lista sea larga.
    /// </summary>
    public static async Task<DateTime?> AskDayAsync(IDialogService dialogs, string title, DateTime today, DateTime last, DateTime? except = null)
    {
        var near = DBManager.WeekStartOf(today).AddDays(13);
        var later = near < last ? AppResources.WeekPlan_Later : null;
        var (day, choice) = await AskAsync(today, near < last ? near : last, later);
        if (day is not null || choice is null || choice != later) return day;

        var weeks = new Dictionary<string, DateTime>();
        for (var monday = near.AddDays(1); monday <= last; monday = monday.AddDays(7)) weeks.Add(WeekOption(monday, last), monday);
        var week = await dialogs.ChooseAsync(title, AppResources.Common_Cancel, null, [.. weeks.Keys]);
        if (week is null || !weeks.TryGetValue(week, out var start)) return null;
        return (await AskAsync(start, start.AddDays(6) < last ? start.AddDays(6) : last, null)).Day;

        async Task<(DateTime? Day, string? Choice)> AskAsync(DateTime from, DateTime to, string? extra)
        {
            var options = Enumerable.Range(0, (to - from).Days + 1)
                .Select(offset => from.AddDays(offset))
                .Where(option => option != except)
                .ToDictionary(option => DayOption(option, today));
            var picked = await dialogs.ChooseAsync(title, AppResources.Common_Cancel, null,
                extra is null ? [.. options.Keys] : [.. options.Keys, extra]);
            return (picked is not null && options.TryGetValue(picked, out var chosen) ? chosen : null, picked);
        }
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

    // «Semana del 11 al 17 de enero»; la última puede quedarse en un solo día.
    private static string WeekOption(DateTime monday, DateTime last)
    {
        var sunday = monday.AddDays(6) < last ? monday.AddDays(6) : last;
        return monday == sunday ? LongDay(monday) : ProgressViewModel.FormatWeekRange(monday, sunday);
    }

    // «Hoy · Martes, 29 de diciembre».
    private static string DayOption(DateTime day, DateTime today) => (day - today).Days switch
    {
        0 => AppResources.Shell_Today + AppResources.Common_Separator + LongDay(day),
        1 => AppResources.WeekPlan_Tomorrow + AppResources.Common_Separator + LongDay(day),
        _ => LongDay(day)
    };
}
