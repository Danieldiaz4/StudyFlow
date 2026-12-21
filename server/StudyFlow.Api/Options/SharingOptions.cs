namespace StudyFlow.Api.Options;

/// <summary>Límites de publicaciones y actividad (sección <c>Sharing</c>).</summary>
public sealed class SharingOptions
{
    public const string SectionName = "Sharing";

    /// <summary>Publicaciones por cuenta (logros y metas). Orientativo ante peticiones simultáneas, como los demás.</summary>
    public int MaxPostsPerAccount { get; set; } = 500;

    /// <summary>Metas semanales más recientes que devuelve <c>GET /me/posts</c>.</summary>
    public int RecentWeeklyGoals { get; set; } = 20;
}
