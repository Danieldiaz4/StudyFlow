using SQLite;

namespace StudyFlow.Models;

/// <summary>
/// Estado de la sesión de estudio en curso (fila única). Permite recuperar el cronómetro y la nota
/// si el sistema cierra la app; al finalizar se convierte en un <see cref="StudySession"/> y se borra.
/// </summary>
[Table("ActiveStudySession")]
public sealed class ActiveStudySession
{
    public const int SingletonId = 1;

    [PrimaryKey]
    public int Id { get; set; } = SingletonId;
    public string GoalId { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    /// <summary>Tiempo contado antes de la última pausa.</summary>
    public long AccumulatedTicks { get; set; }
    /// <summary>Hora (UTC) en que se inició o reanudó el cronómetro; <c>null</c> si está en pausa.</summary>
    public DateTime? RunningSinceUtc { get; set; }
    public string? Notes { get; set; }
    /// <summary>Modo y bloques con los que se inició: no cambian hasta finalizar la sesión.</summary>
    public SessionMode Mode { get; set; }
    public int PomodoroStudyMinutes { get; set; }
    public int PomodoroBreakMinutes { get; set; }
    /// <summary>Duración elegida en modo Libre, en minutos; 0 = sin límite.</summary>
    public int FreeMinutes { get; set; }
}
