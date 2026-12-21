namespace StudyFlow.Models;

/// <summary>Inicio y duración de una sesión, sin la nota: lo justo para las estadísticas.</summary>
public sealed class SessionTime
{
    public DateTime StartedAtUtc { get; set; }
    public int DurationSeconds { get; set; }
}
