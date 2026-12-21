namespace StudyFlow.Models;

// Contrato HTTP de publicaciones, vitrina, perfil de amistades, actividad y reacciones (etapa 3, /api/v1, JSON camelCase).
// Las fechas de respuesta son DateTime: el servidor puede enviarlas sin zona (se interpretan como UTC con
// SharingApiDates.AsUtc). Los IsComplete detectan campos que faltan: el deserializador los deja en null o en su valor
// por defecto aunque el tipo no lo admita. ToString no muestra nombres visibles.

/// <summary>Valores del campo <c>kind</c> de una publicación.</summary>
public static class PostKinds
{
    public const string Achievement = "achievement";
    public const string WeeklyGoal = "weekly_goal";

    public static string ToApiValue(SocialPostKind kind) => kind switch
    {
        SocialPostKind.Achievement => Achievement,
        SocialPostKind.WeeklyGoal => WeeklyGoal,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de publicación desconocido.")
    };

    /// <summary>Tipo de la publicación, o null si el servidor envía uno que esta versión de la app no conoce.</summary>
    public static SocialPostKind? Parse(string? value) => value switch
    {
        Achievement => SocialPostKind.Achievement,
        WeeklyGoal => SocialPostKind.WeeklyGoal,
        _ => null
    };
}

/// <summary>Cuerpo de <c>POST /me/posts</c>. <see cref="OccurredAtUtc"/> va con <c>Kind = Utc</c> (se serializa con «Z»).</summary>
public sealed record CreatePostRequest(
    Guid Id,
    string Kind,
    string? AchievementId,
    string? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc);

/// <summary>Publicación tal como la devuelve la API.</summary>
public sealed record PostDto(
    Guid Id,
    string Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc)
{
    public bool IsComplete => Id != Guid.Empty && !string.IsNullOrEmpty(Kind) && OccurredAtUtc != default && CreatedAtUtc != default;

    public override string ToString() => $"{nameof(PostDto)} {{ Id = {Id}, Kind = {Kind} }}";
}

/// <summary>Respuesta de <c>GET /me/posts</c>.</summary>
public sealed record PostsResponse(IReadOnlyList<PostDto> Items)
{
    public bool IsComplete => Items is not null && Items.All(p => p is not null && p.IsComplete);

    public override string ToString() => $"{nameof(PostsResponse)} {{ Items = {Items?.Count} }}";
}

/// <summary>Cuerpo de <c>PUT /me/showcase</c> (hasta 3 logros distintos, en orden).</summary>
public sealed record UpdateShowcaseRequest(IReadOnlyList<string> AchievementIds);

/// <summary>Respuesta de <c>PUT /me/showcase</c>.</summary>
public sealed record ShowcaseResponse(IReadOnlyList<string> AchievementIds)
{
    public bool IsComplete => AchievementIds is not null && AchievementIds.All(id => !string.IsNullOrEmpty(id));
}

/// <summary>Respuesta de <c>GET /friends/{accountId}/profile</c>.</summary>
public sealed record FriendProfileResponse(
    Guid AccountId,
    string DisplayName,
    IReadOnlyList<PostDto> Showcase,
    IReadOnlyList<PostDto> Achievements)
{
    public bool IsComplete =>
        AccountId != Guid.Empty && DisplayName is not null && Showcase is not null && Achievements is not null &&
        Showcase.All(p => p is not null && p.IsComplete) && Achievements.All(p => p is not null && p.IsComplete);

    public override string ToString() =>
        $"{nameof(FriendProfileResponse)} {{ AccountId = {AccountId}, Showcase = {Showcase?.Count}, Achievements = {Achievements?.Count} }}";
}

/// <summary>Autor de una publicación de la actividad (nunca el correo).</summary>
public sealed record PostAuthorDto(Guid AccountId, string DisplayName)
{
    public bool IsComplete => AccountId != Guid.Empty && DisplayName is not null;

    public override string ToString() => $"{nameof(PostAuthorDto)} {{ AccountId = {AccountId} }}";
}

/// <summary>Recuentos por tipo y la reacción propia (<c>mine</c>: null si no se ha reaccionado).</summary>
public sealed record ReactionSummaryDto(int Applause, int Cheer, int Fire, int Party, string? Mine)
{
    public bool IsComplete => Applause >= 0 && Cheer >= 0 && Fire >= 0 && Party >= 0;
}

/// <summary>Elemento de <c>GET /feed</c>: los campos de <see cref="PostDto"/> más autor, si es propia y reacciones.</summary>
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
    ReactionSummaryDto Reactions)
{
    public bool IsComplete =>
        Id != Guid.Empty && !string.IsNullOrEmpty(Kind) && OccurredAtUtc != default && CreatedAtUtc != default &&
        Author is not null && Author.IsComplete && Reactions is not null && Reactions.IsComplete;

    public override string ToString() => $"{nameof(FeedItemDto)} {{ Id = {Id}, Kind = {Kind}, IsOwn = {IsOwn} }}";
}

/// <summary>Respuesta de <c>GET /feed</c>. <see cref="NextCursor"/> es null cuando no hay más páginas.</summary>
public sealed record FeedResponse(IReadOnlyList<FeedItemDto> Items, string? NextCursor)
{
    public bool IsComplete => Items is not null && Items.All(i => i is not null && i.IsComplete);

    public override string ToString() => $"{nameof(FeedResponse)} {{ Items = {Items?.Count}, HasMore = {NextCursor is not null} }}";
}

/// <summary>Cuerpo de <c>PUT /posts/{id}/reaction</c>: <c>applause</c>, <c>cheer</c>, <c>fire</c> o <c>party</c>.</summary>
public sealed record SetReactionRequest(string Type);

/// <summary>Conversión de las fechas de la API.</summary>
public static class SharingApiDates
{
    /// <summary>Una fecha sin zona se toma como UTC; una local se convierte.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
