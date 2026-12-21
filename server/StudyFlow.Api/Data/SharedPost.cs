namespace StudyFlow.Api.Data;

/// <summary>Tipo de publicación de la actividad.</summary>
public enum SharedPostKind : byte
{
    Achievement = 1,
    WeeklyGoal = 2
}

/// <summary>
/// Publicación de la actividad: un logro compartido o la meta semanal global cumplida. El <see cref="Id"/> lo genera
/// la app de forma determinista (reintentos y otros dispositivos usan el mismo); además, los índices únicos
/// filtrados impiden dos publicaciones del mismo logro o de la misma semana por autor. Nunca guarda nombres de
/// temas, objetivos ni notas.
/// </summary>
public sealed class SharedPost
{
    public const int AchievementIdMaxLength = 64;

    public Guid Id { get; set; }

    public Guid AuthorId { get; set; }

    public AppUser? Author { get; set; }

    public SharedPostKind Kind { get; set; }

    /// <summary>Solo con <see cref="SharedPostKind.Achievement"/>; uno de <c>AchievementIds.All</c>.</summary>
    public string? AchievementId { get; set; }

    /// <summary>Solo con <see cref="SharedPostKind.WeeklyGoal"/>: lunes local de la semana.</summary>
    public DateOnly? WeekStart { get; set; }

    /// <summary>Solo con <see cref="SharedPostKind.WeeklyGoal"/>: minutos objetivo de la meta global (1–10 080).</summary>
    public int? GoalMinutes { get; set; }

    /// <summary>Momento del desbloqueo o del cumplimiento según el dispositivo.</summary>
    public DateTime OccurredAtUtc { get; set; }

    /// <summary>Momento en que el servidor la guardó (orden de la actividad).</summary>
    public DateTime CreatedAtUtc { get; set; }
}
