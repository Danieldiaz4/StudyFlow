using System.Globalization;
using StudyFlow.Models;
using StudyFlow.Resources.Strings;

namespace StudyFlow.ViewModel;

/// <summary>
/// Logro propio en Tú. Reutiliza los textos de progreso y fecha de los oficiales; no tiene nivel y nunca se destaca ni se comparte.
/// </summary>
public sealed class CustomAchievementItem(CustomAchievementProgress value, TimeProvider? time = null)
    : AchievementItem(ToProgress(value), featured: false, time)
{
    /// <summary>«40 horas».</summary>
    public string Goal => FormatGoal(value.Achievement.Family, value.Achievement.Target);
    /// <summary>Conseguido, solo se puede borrar.</summary>
    public bool CanEdit => !IsUnlocked;
    /// <summary>«Selectividad, 40 horas de Matemáticas, bloqueado, te faltan 12 horas.».</summary>
    public override string Description => IsUnlocked
        ? $"{Name}, {Condition}, {LowerFirst(Recognition)}."
        : $"{Name}, {Condition}, {LowerFirst(AppResources.Profile_Locked)}, {LowerFirst(SpokenRemaining)}.";
    public string EditDescription => string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_EditDescription, Name);
    public string DeleteDescription => string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_DeleteDescription, Name);

    internal void Update(CustomAchievementProgress progress)
    {
        value = progress;
        Update(ToProgress(progress), position: -1, featuredCount: 0, maxFeatured: 0);
    }

    /// <summary>«40 horas», «1 sesión» o «7 días seguidos».</summary>
    internal static string FormatGoal(CustomAchievementFamily family, int target)
    {
        var (one, other) = family switch
        {
            CustomAchievementFamily.Hours => (AppResources.CustomAchievement_Hours_One, AppResources.CustomAchievement_Hours_Other),
            CustomAchievementFamily.Sessions => (AppResources.CustomAchievement_Sessions_One, AppResources.CustomAchievement_Sessions_Other),
            CustomAchievementFamily.Days => (AppResources.CustomAchievement_Days_One, AppResources.CustomAchievement_Days_Other),
            _ => (AppResources.CustomAchievement_Days_One, AppResources.CustomAchievement_Streak_Other)
        };
        return target == 1 ? one : string.Format(CultureInfo.CurrentCulture, other, target);
    }

    /// <summary>«40 horas de Matemáticas»; sin tema, solo la cifra. Si el tema ya no existe, lo dice.</summary>
    internal static string FormatCondition(CustomAchievementFamily family, int target, bool hasTopic, string? topicName)
    {
        var goal = FormatGoal(family, target);
        if (!hasTopic) return goal;
        return topicName is null
            ? string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_WithDeletedTopic, goal)
            : string.Format(CultureInfo.CurrentCulture, AppResources.CustomAchievement_WithTopic, goal, topicName);
    }

    // Solo para la presentación: ni la definición entra en el catálogo ni el desbloqueo en su tabla.
    private static AchievementProgress ToProgress(CustomAchievementProgress progress)
    {
        var achievement = progress.Achievement;
        var definition = new AchievementDefinition(achievement.Id, () => achievement.Name,
            () => FormatCondition(achievement.Family, achievement.Target, achievement.TopicId is not null, progress.TopicName),
            achievement.Condition, achievement.ConditionTarget, Level: 1, achievement.Symbol);
        return new(definition, progress.Current, achievement.UnlockedAtUtc is not { } unlockedAt ? null
            : new AchievementUnlock { AchievementId = achievement.Id, RecognizedAtUtc = unlockedAt });
    }
}
