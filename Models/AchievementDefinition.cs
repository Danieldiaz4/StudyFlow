using StudyFlow.Helpers;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

public enum AchievementCondition { Sessions, Days, WeekDays, Streak, WeeklyGoal, Return, Seconds }

/// <summary>
/// Logro del catálogo. El nombre y la descripción se leen de <see cref="AppResources"/> al usarlos, en el idioma
/// actual; al servidor solo se envía <see cref="Id"/>.
/// </summary>
public sealed record AchievementDefinition(string Id, Func<string> NameText, Func<string> DescriptionText, string Icon,
    AchievementCondition Condition, long Target)
{
    public string Name => NameText();
    public string Description => DescriptionText();
}

public static class AchievementCatalog
{
    public const int Version = 1;
    public static IReadOnlyList<AchievementDefinition> All { get; } = Array.AsReadOnly(new AchievementDefinition[]
    {
        new("first-session", static () => AppResources.AchievementDefinition_FirstSessionName,
            static () => AppResources.AchievementDefinition_FirstSessionDescription, Icons.PlayArrow, AchievementCondition.Sessions, 1),
        new("sessions-10", static () => AppResources.AchievementDefinition_Sessions10Name,
            static () => AppResources.AchievementDefinition_Sessions10Description, Icons.Checklist, AchievementCondition.Sessions, 10),
        new("sessions-25", static () => AppResources.AchievementDefinition_Sessions25Name,
            static () => AppResources.AchievementDefinition_Sessions25Description, Icons.Checklist, AchievementCondition.Sessions, 25),
        new("days-7", static () => AppResources.AchievementDefinition_Days7Name,
            static () => AppResources.AchievementDefinition_Days7Description, Icons.Schedule, AchievementCondition.Days, 7),
        new("days-30", static () => AppResources.AchievementDefinition_Days30Name,
            static () => AppResources.AchievementDefinition_Days30Description, Icons.Schedule, AchievementCondition.Days, 30),
        new("week-days-4", static () => AppResources.AchievementDefinition_WeekDays4Name,
            static () => AppResources.AchievementDefinition_WeekDays4Description, Icons.Fire, AchievementCondition.WeekDays, 4),
        new("streak-3", static () => AppResources.AchievementDefinition_Streak3Name,
            static () => AppResources.AchievementDefinition_Streak3Description, Icons.Fire, AchievementCondition.Streak, 3),
        new("weekly-goal", static () => AppResources.AchievementDefinition_WeeklyGoalName,
            static () => AppResources.AchievementDefinition_WeeklyGoalDescription, Icons.Flag, AchievementCondition.WeeklyGoal, 1),
        new("return-7", static () => AppResources.AchievementDefinition_Return7Name,
            static () => AppResources.AchievementDefinition_Return7Description, Icons.Unarchive, AchievementCondition.Return, 1),
        new("hours-10", static () => AppResources.AchievementDefinition_Hours10Name,
            static () => AppResources.AchievementDefinition_Hours10Description, Icons.Timer, AchievementCondition.Seconds, 36000),
        new("hours-50", static () => AppResources.AchievementDefinition_Hours50Name,
            static () => AppResources.AchievementDefinition_Hours50Description, Icons.Timer, AchievementCondition.Seconds, 180000),
        new("hours-100", static () => AppResources.AchievementDefinition_Hours100Name,
            static () => AppResources.AchievementDefinition_Hours100Description, Icons.Timer, AchievementCondition.Seconds, 360000)
    });
    private static readonly Dictionary<string, AchievementDefinition> ById = All.ToDictionary(x => x.Id, StringComparer.Ordinal);

    public static bool IsKnown(string id) => ById.ContainsKey(id);

    /// <summary>Definición del logro (nombre, descripción, icono), o <see langword="null"/> si el identificador no es del catálogo.</summary>
    public static AchievementDefinition? Find(string id) => ById.GetValueOrDefault(id);
}
