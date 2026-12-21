using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

// Modelos de compartir logros y reacciones (etapa 3) para las pantallas. Solo viven en memoria. Nunca contienen
// nombres de temas, objetivos ni notas; de otras cuentas, solo su accountId y su nombre visible.

/// <summary>Estado de un logro propio en la actividad.</summary>
public enum AchievementShareState
{
    /// <summary>Sin publicar (o con una retirada pendiente de enviar).</summary>
    NotShared,
    /// <summary>Publicación en la cola local, aún sin confirmar por el servidor.</summary>
    Pending,
    /// <summary>Publicación confirmada por el servidor.</summary>
    Shared
}

/// <summary>Tipos de reacción (mismos valores que <c>PostReaction.Type</c> en la API).</summary>
public enum ReactionType
{
    /// <summary>Aplauso.</summary>
    Applause = 1,
    /// <summary>Ánimo.</summary>
    Cheer = 2,
    /// <summary>Fuego.</summary>
    Fire = 3,
    /// <summary>Fiesta.</summary>
    Party = 4
}

/// <summary>Conversión de <see cref="ReactionType"/> con el contrato HTTP.</summary>
public static class ReactionTypes
{
    public static IReadOnlyList<ReactionType> All { get; } = Array.AsReadOnly(new[] { ReactionType.Applause, ReactionType.Cheer, ReactionType.Fire, ReactionType.Party });

    /// <exception cref="ArgumentOutOfRangeException">Si el valor no está definido.</exception>
    public static string ToApiValue(ReactionType type) => type switch
    {
        ReactionType.Applause => "applause",
        ReactionType.Cheer => "cheer",
        ReactionType.Fire => "fire",
        ReactionType.Party => "party",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de reacción desconocido.")
    };

    /// <summary>Tipo del valor de la API, o null si es null o desconocido.</summary>
    public static ReactionType? Parse(string? value) => value switch
    {
        "applause" => ReactionType.Applause,
        "cheer" => ReactionType.Cheer,
        "fire" => ReactionType.Fire,
        "party" => ReactionType.Party,
        _ => null
    };

    /// <summary>Nombre visible en el idioma de la app (Aplauso, Ánimo, Fuego, Fiesta).</summary>
    public static string DisplayName(ReactionType type) => type switch
    {
        ReactionType.Applause => AppResources.SharingModels_ReactionApplause,
        ReactionType.Cheer => AppResources.SharingModels_ReactionCheer,
        ReactionType.Fire => AppResources.SharingModels_ReactionFire,
        ReactionType.Party => AppResources.SharingModels_ReactionParty,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de reacción desconocido.")
    };
}

/// <summary>Recuentos de cada reacción y la propia. Nunca dice quién reaccionó.</summary>
public sealed record ReactionSummary(int Applause, int Cheer, int Fire, int Party, ReactionType? Mine)
{
    public static readonly ReactionSummary Empty = new(0, 0, 0, 0, null);

    public int Total => Applause + Cheer + Fire + Party;

    public int CountOf(ReactionType type) => type switch
    {
        ReactionType.Applause => Applause,
        ReactionType.Cheer => Cheer,
        ReactionType.Fire => Fire,
        ReactionType.Party => Party,
        _ => 0
    };

    public static ReactionSummary From(ReactionSummaryDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new(dto.Applause, dto.Cheer, dto.Fire, dto.Party, ReactionTypes.Parse(dto.Mine));
    }
}

/// <summary>Publicación (propia o de una amistad) sin autor: logros del perfil y vitrina.</summary>
/// <param name="AchievementId">Solo en <see cref="SocialPostKind.Achievement"/>.</param>
/// <param name="WeekStart">Lunes de la semana; solo en <see cref="SocialPostKind.WeeklyGoal"/>.</param>
/// <param name="GoalMinutes">Minutos de la meta global; solo en <see cref="SocialPostKind.WeeklyGoal"/>.</param>
public sealed record SharedPost(
    Guid PostId,
    SocialPostKind Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc)
{
    /// <summary>Definición del logro, o null si no es un logro o el Id no es del catálogo de esta versión.</summary>
    public AchievementDefinition? Achievement => AchievementId is null ? null : AchievementCatalog.Find(AchievementId);
}

/// <summary>Elemento de la actividad.</summary>
/// <param name="IsOwn">Publicación propia: se ofrece «Retirar» en lugar de reaccionar.</param>
public sealed record ActivityItem(
    Guid PostId,
    SocialPostKind Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc,
    Guid AuthorAccountId,
    string AuthorDisplayName,
    bool IsOwn,
    ReactionSummary Reactions)
{
    /// <summary>Definición del logro, o null si no es un logro o el Id no es del catálogo de esta versión.</summary>
    public AchievementDefinition? Achievement => AchievementId is null ? null : AchievementCatalog.Find(AchievementId);

    public override string ToString() => $"{nameof(ActivityItem)} {{ PostId = {PostId}, Kind = {Kind}, IsOwn = {IsOwn} }}";
}

/// <summary>
/// Actividad cargada hasta ahora (todas las páginas pedidas, en orden). <see cref="NextCursor"/> sirve para pedir la
/// siguiente con <c>GetFeedAsync(cursor)</c>; null si no hay más.
/// </summary>
/// <param name="Items">Con la primera página, solo esa página; con un cursor, las acumuladas más la nueva.</param>
public sealed record ActivityPage(IReadOnlyList<ActivityItem> Items, string? NextCursor, DateTimeOffset RetrievedAtUtc)
{
    /// <summary>true si sale de la caché en memoria porque la consulta falló (sin conexión, servidor caído...).</summary>
    public bool IsFromCache { get; init; }

    public bool HasMore => NextCursor is not null;

    public bool IsEmpty => Items.Count == 0;

    public override string ToString() =>
        $"{nameof(ActivityPage)} {{ Items = {Items.Count}, HasMore = {HasMore}, IsFromCache = {IsFromCache} }}";
}

/// <summary>Perfil de una amistad: vitrina (en orden) y todos sus logros compartidos.</summary>
public sealed record FriendProfile(
    Guid AccountId,
    string DisplayName,
    IReadOnlyList<SharedPost> Showcase,
    IReadOnlyList<SharedPost> Achievements,
    DateTimeOffset RetrievedAtUtc)
{
    /// <summary>true si sale de la caché en memoria porque la consulta falló.</summary>
    public bool IsFromCache { get; init; }

    public override string ToString() =>
        $"{nameof(FriendProfile)} {{ AccountId = {AccountId}, Showcase = {Showcase.Count}, Achievements = {Achievements.Count}, IsFromCache = {IsFromCache} }}";
}

/// <summary>
/// Estado de compartir de cada logro del catálogo para la cuenta vigente. <see cref="IsServerStateKnown"/> es false si
/// no se pudo consultar al servidor en esta ejecución: entonces solo se distinguen <see cref="AchievementShareState.Pending"/>
/// (cola local) y <see cref="AchievementShareState.NotShared"/>.
/// </summary>
public sealed record MySharingState(IReadOnlyDictionary<string, AchievementShareState> Achievements, bool IsServerStateKnown)
{
    public AchievementShareState StateOf(string achievementId) =>
        Achievements.TryGetValue(achievementId, out var state) ? state : AchievementShareState.NotShared;

    public override string ToString() =>
        $"{nameof(MySharingState)} {{ Shared = {Achievements.Count(a => a.Value == AchievementShareState.Shared)}, " +
        $"Pending = {Achievements.Count(a => a.Value == AchievementShareState.Pending)}, IsServerStateKnown = {IsServerStateKnown} }}";
}
