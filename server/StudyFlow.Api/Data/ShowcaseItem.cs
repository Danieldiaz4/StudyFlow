namespace StudyFlow.Api.Data;

/// <summary>
/// Logro de la vitrina pública de la cuenta (posiciones 0–2). Solo se admiten logros con publicación del autor; si
/// la publicación se retira, el elemento se borra en la misma operación, y las lecturas lo cruzan con las
/// publicaciones existentes por si acaso.
/// </summary>
public sealed class ShowcaseItem
{
    public const int MaxItems = 3;

    public Guid UserId { get; set; }

    public AppUser? User { get; set; }

    public int Position { get; set; }

    public string AchievementId { get; set; } = string.Empty;
}
