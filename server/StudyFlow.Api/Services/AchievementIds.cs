namespace StudyFlow.Api.Services;

/// <summary>
/// Catálogo de logros que se pueden publicar: los mismos identificadores que <c>Models/AchievementDefinition.cs</c>
/// de la app. Si la app añade un logro, hay que añadirlo aquí (si no, publicarlo responde 400 <c>invalid_achievement</c>).
/// </summary>
public static class AchievementIds
{
    public static readonly IReadOnlyList<string> All =
    [
        "first-session",
        "sessions-10",
        "sessions-25",
        "sessions-100",
        "sessions-250",
        "days-7",
        "days-30",
        "days-100",
        "days-365",
        "week-days-4",
        "streak-3",
        "streak-7",
        "streak-30",
        "weekly-goal",
        "weekly-goals-4",
        "weekly-goals-12",
        "return-7",
        "hours-10",
        "hours-50",
        "hours-100",
        "hours-250",
        "hours-500"
    ];

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    /// <summary>Comparación exacta (sensible a mayúsculas).</summary>
    public static bool IsKnown(string? id) => id is not null && Known.Contains(id);
}
