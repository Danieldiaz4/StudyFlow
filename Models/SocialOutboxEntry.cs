using SQLite;

namespace StudyFlow.Models;

/// <summary>Operación pendiente sobre una publicación social.</summary>
public enum SocialOutboxOperation
{
    Publish = 1,
    Retract = 2,
}

/// <summary>Tipo de publicación social (mismos valores que <c>SharedPost.Kind</c> en la API).</summary>
public enum SocialPostKind
{
    Achievement = 1,
    WeeklyGoal = 2,
}

/// <summary>
/// Operación social pendiente de enviar a la API (cola sin conexión). Una sola fila por <see cref="PostId"/>:
/// una operación nueva sustituye a la pendiente. No viaja en las copias de seguridad.
/// </summary>
public sealed class SocialOutboxEntry
{
    public const int AchievementIdMaxLength = 64;
    public const int LastErrorMaxLength = 500;

    /// <summary>Id determinista de la publicación (GUID en texto).</summary>
    [PrimaryKey, MaxLength(36)]
    public string PostId { get; set; } = string.Empty;

    /// <summary>Cuenta que encoló la operación.</summary>
    [Indexed, MaxLength(36)]
    public string AccountId { get; set; } = string.Empty;

    public SocialOutboxOperation Operation { get; set; }

    public SocialPostKind Kind { get; set; }

    [MaxLength(AchievementIdMaxLength)]
    public string? AchievementId { get; set; }

    /// <summary>Lunes local de la semana en formato <c>yyyy-MM-dd</c>; solo para metas semanales.</summary>
    [MaxLength(10)]
    public string? WeekStart { get; set; }

    public int? GoalMinutes { get; set; }

    private DateTime _occurredAtUtc;
    public DateTime OccurredAtUtc
    {
        get => _occurredAtUtc;
        set => _occurredAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    private DateTime _enqueuedAtUtc;
    public DateTime EnqueuedAtUtc
    {
        get => _enqueuedAtUtc;
        set => _enqueuedAtUtc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    public int Attempts { get; set; }

    [MaxLength(LastErrorMaxLength)]
    public string? LastError { get; set; }
}
