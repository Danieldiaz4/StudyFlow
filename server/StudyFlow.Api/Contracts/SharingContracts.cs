namespace StudyFlow.Api.Contracts;

// Contrato v1: publicaciones, vitrina, perfil de amistades, actividad y reacciones (etapa 3). JSON camelCase.
// Las propiedades de entrada son anulables para poder validar cuerpos incompletos con 400.
// Nunca se expone el email de otra cuenta: solo su accountId y su displayName.

/// <summary>Valores del campo <c>kind</c> de una publicación.</summary>
public static class PostKinds
{
    public const string Achievement = "achievement";
    public const string WeeklyGoal = "weekly_goal";
}

/// <summary>Valores del campo <c>type</c> de una reacción.</summary>
public static class ReactionTypes
{
    public const string Applause = "applause";
    public const string Cheer = "cheer";
    public const string Fire = "fire";
    public const string Party = "party";

    public static readonly IReadOnlyList<string> All = [Applause, Cheer, Fire, Party];
}

/// <summary>
/// <c>kind</c>: <c>achievement</c> (con <c>achievementId</c>) o <c>weekly_goal</c> (con <c>weekStart</c> en
/// <c>yyyy-MM-dd</c>, lunes, y <c>goalMinutes</c>). Los campos del otro tipo deben ir ausentes o nulos.
/// </summary>
public sealed record CreatePostRequest(
    Guid? Id,
    string? Kind,
    string? AchievementId,
    string? WeekStart,
    int? GoalMinutes,
    DateTime? OccurredAtUtc);

public sealed record PostDto(
    Guid Id,
    string Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc);

public sealed record PostsResponse(IReadOnlyList<PostDto> Items);

public sealed record UpdateShowcaseRequest(IReadOnlyList<string?>? AchievementIds);

public sealed record ShowcaseResponse(IReadOnlyList<string> AchievementIds);

public sealed record FriendProfileResponse(
    Guid AccountId,
    string DisplayName,
    IReadOnlyList<PostDto> Showcase,
    IReadOnlyList<PostDto> Achievements);

public sealed record PostAuthorDto(Guid AccountId, string DisplayName);

/// <summary>Recuentos por tipo y la reacción de la cuenta autenticada (<c>null</c> si no ha reaccionado).</summary>
public sealed record ReactionSummaryDto(int Applause, int Cheer, int Fire, int Party, string? Mine);

/// <summary>Campos de <see cref="PostDto"/> más el autor, si es propia y las reacciones.</summary>
public sealed record FeedItemDto(
    Guid Id,
    string Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc,
    PostAuthorDto Author,
    bool IsOwn,
    ReactionSummaryDto Reactions);

/// <summary><c>nextCursor</c> es <c>null</c> cuando no hay más páginas.</summary>
public sealed record FeedResponse(IReadOnlyList<FeedItemDto> Items, string? NextCursor);

public sealed record SetReactionRequest(string? Type);
