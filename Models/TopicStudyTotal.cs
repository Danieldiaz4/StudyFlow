namespace StudyFlow.Models;

/// <summary>Fila de <c>DBManager.GetStudiedSecondsByTopicAsync</c>: tiempo total estudiado de un tema.</summary>
public sealed class TopicStudyTotal
{
    public string TopicId { get; set; } = string.Empty;
    public int TotalSeconds { get; set; }
}
