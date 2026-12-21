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
        "days-7",
        "days-30",
        "week-days-4",
        "streak-3",
        "weekly-goal",
        "return-7",
        "hours-10",
        "hours-50",
        "hours-100"
    ];

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    /// <summary>Comparación exacta (sensible a mayúsculas).</summary>
    public static bool IsKnown(string? id) => id is not null && Known.Contains(id);
}
