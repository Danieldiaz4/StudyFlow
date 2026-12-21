namespace StudyFlow.Api.Tests;

// Réplicas de los contratos de publicaciones, vitrina, actividad, reacciones y perfil (etapa 3).
// Las fechas se leen como DateTimeOffset para comparar en UTC; <c>weekStart</c> como DateOnly.

public sealed record PostDto(
    Guid Id,
    string Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset CreatedAtUtc);

public sealed record PostsDto(List<PostDto> Items);

public sealed record ShowcaseDto(List<string> AchievementIds);

public sealed record FriendProfileDto(
    Guid AccountId,
    string DisplayName,
    List<PostDto> Showcase,
    List<PostDto> Achievements);

public sealed record PostAuthorDto(Guid AccountId, string DisplayName);

public sealed record ReactionSummaryDto(int Applause, int Cheer, int Fire, int Party, string? Mine);

public sealed record FeedItemDto(
    Guid Id,
    string Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset CreatedAtUtc,
    PostAuthorDto Author,
    bool IsOwn,
    ReactionSummaryDto Reactions);

public sealed record FeedDto(List<FeedItemDto> Items, string? NextCursor);
