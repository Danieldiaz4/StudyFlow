using SQLite;

namespace StudyFlow.Models;

public sealed class StudyTopic
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;
}
