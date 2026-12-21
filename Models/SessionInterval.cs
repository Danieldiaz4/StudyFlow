namespace StudyFlow.Models;

/// <summary>Id, inicio y duración de una sesión, sin la nota ni el objetivo: lo justo para las contribuciones a retos.</summary>
public sealed class SessionInterval
{
    public string Id { get; set; } = string.Empty;
    /// <summary>UTC (sqlite-net lo devuelve sin <see cref="DateTimeKind"/>).</summary>
    public DateTime StartedAtUtc { get; set; }
    public int DurationSeconds { get; set; }
}
