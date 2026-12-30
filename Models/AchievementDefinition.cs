using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary><see cref="WeeklyGoal"/> mide la mejor semana (0 a 1) y <see cref="GoalWeeks"/>, en cuántas se cumplió una meta.</summary>
public enum AchievementCondition { Sessions, Days, WeekDays, Streak, WeeklyGoal, Return, Seconds, GoalWeeks }

/// <summary>
/// Dibujo del logro (<c>Helpers/AchievementBadgeView</c>): uno por familia y, para los propios, unos cuantos más. El número se
/// guarda en SQLite (<see cref="CustomAchievement.Icon"/>): no se cambia ni se reutiliza.
/// </summary>
public enum AchievementSymbol
{
    /// <summary>Logro de una versión posterior de la app, que esta no conoce.</summary>
    Unknown = 0,
    Hours = 1,
    Sessions = 2,
    Days = 3,
    Streak = 4,
    Goal = 5,
    /// <summary>Cuatro días en una misma semana.</summary>
    Week = 6,
    Return = 7,
    // Solo para los logros propios.
    Pencil = 8,
    Graduation = 9,
    Flask = 10,
    Code = 11,
    Speech = 12,
    Chart = 13,
    Music = 14
}

/// <summary>
/// Logro del catálogo. El nombre y la descripción se leen de <see cref="AppResources"/> al usarlos, en el idioma
/// actual; al servidor solo se envía <see cref="Id"/>. <see cref="Level"/> va de 1 a <see cref="AchievementCatalog.MaxLevel"/>.
/// <see cref="Icon"/> es el dibujo elegido en un logro propio; sin él, el de su familia.
/// </summary>
public sealed record AchievementDefinition(string Id, Func<string> NameText, Func<string> DescriptionText,
    AchievementCondition Condition, long Target, int Level, AchievementSymbol? Icon = null)
{
    public string Name => NameText();
    public string Description => DescriptionText();

    public AchievementSymbol Symbol => Icon ?? SymbolOf(Condition);

    public static AchievementSymbol SymbolOf(AchievementCondition condition) => condition switch
    {
        AchievementCondition.Seconds => AchievementSymbol.Hours,
        AchievementCondition.Sessions => AchievementSymbol.Sessions,
        AchievementCondition.Days => AchievementSymbol.Days,
        AchievementCondition.Streak => AchievementSymbol.Streak,
        AchievementCondition.WeeklyGoal or AchievementCondition.GoalWeeks => AchievementSymbol.Goal,
        AchievementCondition.WeekDays => AchievementSymbol.Week,
        AchievementCondition.Return => AchievementSymbol.Return,
        _ => AchievementSymbol.Unknown
    };
}

public static class AchievementCatalog
{
    /// <summary>
    /// Sube al añadir logros: lo que ya se cumplía al actualizar se reconoce como histórico, sin celebrarlo ni compartirlo.
    /// La 2 añade diez logros a los doce primeros.
    /// </summary>
    public const int Version = 2;
    public const int MaxLevel = 3;

    /// <summary>Dentro de cada familia, de menor a mayor. Los identificadores no cambian: están en los dispositivos y en el servidor.</summary>
    public static IReadOnlyList<AchievementDefinition> All { get; } = Array.AsReadOnly(new AchievementDefinition[]
    {
        new("first-session", static () => AppResources.AchievementDefinition_FirstSessionName,
            static () => AppResources.AchievementDefinition_FirstSessionDescription, AchievementCondition.Sessions, 1, Level: 1),
        new("sessions-10", static () => AppResources.AchievementDefinition_Sessions10Name,
            static () => AppResources.AchievementDefinition_Sessions10Description, AchievementCondition.Sessions, 10, Level: 1),
        new("sessions-25", static () => AppResources.AchievementDefinition_Sessions25Name,
            static () => AppResources.AchievementDefinition_Sessions25Description, AchievementCondition.Sessions, 25, Level: 2),
        new("sessions-100", static () => AppResources.AchievementDefinition_Sessions100Name,
            static () => AppResources.AchievementDefinition_Sessions100Description, AchievementCondition.Sessions, 100, Level: 3),
        new("sessions-250", static () => AppResources.AchievementDefinition_Sessions250Name,
            static () => AppResources.AchievementDefinition_Sessions250Description, AchievementCondition.Sessions, 250, Level: 3),
        new("days-7", static () => AppResources.AchievementDefinition_Days7Name,
            static () => AppResources.AchievementDefinition_Days7Description, AchievementCondition.Days, 7, Level: 1),
        new("days-30", static () => AppResources.AchievementDefinition_Days30Name,
            static () => AppResources.AchievementDefinition_Days30Description, AchievementCondition.Days, 30, Level: 2),
        new("days-100", static () => AppResources.AchievementDefinition_Days100Name,
            static () => AppResources.AchievementDefinition_Days100Description, AchievementCondition.Days, 100, Level: 3),
        new("days-365", static () => AppResources.AchievementDefinition_Days365Name,
            static () => AppResources.AchievementDefinition_Days365Description, AchievementCondition.Days, 365, Level: 3),
        new("week-days-4", static () => AppResources.AchievementDefinition_WeekDays4Name,
            static () => AppResources.AchievementDefinition_WeekDays4Description, AchievementCondition.WeekDays, 4, Level: 1),
        new("streak-3", static () => AppResources.AchievementDefinition_Streak3Name,
            static () => AppResources.AchievementDefinition_Streak3Description, AchievementCondition.Streak, 3, Level: 1),
        new("streak-7", static () => AppResources.AchievementDefinition_Streak7Name,
            static () => AppResources.AchievementDefinition_Streak7Description, AchievementCondition.Streak, 7, Level: 2),
        new("streak-30", static () => AppResources.AchievementDefinition_Streak30Name,
            static () => AppResources.AchievementDefinition_Streak30Description, AchievementCondition.Streak, 30, Level: 3),
        new("weekly-goal", static () => AppResources.AchievementDefinition_WeeklyGoalName,
            static () => AppResources.AchievementDefinition_WeeklyGoalDescription, AchievementCondition.WeeklyGoal, 1, Level: 1),
        new("weekly-goals-4", static () => AppResources.AchievementDefinition_WeeklyGoals4Name,
            static () => AppResources.AchievementDefinition_WeeklyGoals4Description, AchievementCondition.GoalWeeks, 4, Level: 2),
        new("weekly-goals-12", static () => AppResources.AchievementDefinition_WeeklyGoals12Name,
            static () => AppResources.AchievementDefinition_WeeklyGoals12Description, AchievementCondition.GoalWeeks, 12, Level: 3),
        new("return-7", static () => AppResources.AchievementDefinition_Return7Name,
            static () => AppResources.AchievementDefinition_Return7Description, AchievementCondition.Return, 1, Level: 1),
        new("hours-10", static () => AppResources.AchievementDefinition_Hours10Name,
            static () => AppResources.AchievementDefinition_Hours10Description, AchievementCondition.Seconds, 36000, Level: 1),
        new("hours-50", static () => AppResources.AchievementDefinition_Hours50Name,
            static () => AppResources.AchievementDefinition_Hours50Description, AchievementCondition.Seconds, 180000, Level: 2),
        new("hours-100", static () => AppResources.AchievementDefinition_Hours100Name,
            static () => AppResources.AchievementDefinition_Hours100Description, AchievementCondition.Seconds, 360000, Level: 2),
        new("hours-250", static () => AppResources.AchievementDefinition_Hours250Name,
            static () => AppResources.AchievementDefinition_Hours250Description, AchievementCondition.Seconds, 900000, Level: 3),
        new("hours-500", static () => AppResources.AchievementDefinition_Hours500Name,
            static () => AppResources.AchievementDefinition_Hours500Description, AchievementCondition.Seconds, 1800000, Level: 3)
    });
    private static readonly Dictionary<string, AchievementDefinition> ById = All.ToDictionary(x => x.Id, StringComparer.Ordinal);

    public static bool IsKnown(string id) => ById.ContainsKey(id);

    /// <summary>Definición del logro (nombre, descripción, símbolo), o <see langword="null"/> si el identificador no es del catálogo.</summary>
    public static AchievementDefinition? Find(string id) => ById.GetValueOrDefault(id);
}
