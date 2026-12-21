using SQLite;

namespace StudyFlow.Models;

/// <summary>Meta semanal en minutos: una global y, opcionalmente, una por tema.</summary>
public sealed class WeeklyGoal
{
    /// <summary>Clave de la meta global; las de tema usan el Id del tema (GUID), así que no chocan.</summary>
    public const string GlobalId = "global";

    [PrimaryKey, MaxLength(36)]
    public string Id { get; set; } = GlobalId;
    public int Minutes { get; set; }

    /// <summary>Tema de la meta, o <see langword="null"/> si es la global.</summary>
    [Ignore]
    public string? TopicId => Id == GlobalId ? null : Id;

    public static string IdFor(string? topicId) => topicId ?? GlobalId;
}
