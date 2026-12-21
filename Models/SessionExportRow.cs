namespace StudyFlow.Models;

/// <summary>
/// Fila de <c>DBManager.GetSessionsForExportAsync</c>: una sesión terminada con el título de su objetivo y el nombre
/// de su tema. No es una tabla.
/// </summary>
public sealed class SessionExportRow
{
    private DateTime _startedAtUtc;

    /// <summary>Inicio de la sesión en UTC. SQLite guarda ticks sin zona: al leerlos se marcan como UTC.</summary>
    public DateTime StartedAtUtc
    {
        get => _startedAtUtc;
        set => _startedAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    public int DurationSeconds { get; set; }
    public string? Notes { get; set; }
    public string GoalId { get; set; } = string.Empty;
    /// <summary>Título del objetivo, o <see langword="null"/> si el objetivo se borró.</summary>
    public string? GoalTitle { get; set; }
    /// <summary>Nombre del tema, o <see langword="null"/> si el objetivo o su tema ya no existen.</summary>
    public string? TopicName { get; set; }
}
