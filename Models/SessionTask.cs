using SQLite;

namespace StudyFlow.Models;

/// <summary>
/// Tarea corta dentro de un objetivo («Repasar joins»). Mientras está abierta (<see cref="SessionId"/> nulo) aparece en la
/// pantalla de Sesión del objetivo; al finalizar una sesión, las hechas quedan ligadas a ella y las demás siguen abiertas
/// para la siguiente.
/// </summary>
[Table("SessionTasks")]
public sealed class SessionTask
{
    public const int MaxTitleLength = 120;
    /// <summary>Tareas abiertas a la vez por objetivo.</summary>
    public const int MaxOpenPerGoal = 20;

    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    [Indexed]
    public string GoalId { get; set; } = string.Empty;
    /// <summary>Sesión en la que se completó; nulo mientras está abierta.</summary>
    [Indexed]
    public string? SessionId { get; set; }
    [MaxLength(MaxTitleLength)]
    public string Title { get; set; } = string.Empty;
    public bool IsDone { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
