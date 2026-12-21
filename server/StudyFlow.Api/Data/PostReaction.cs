namespace StudyFlow.Api.Data;

/// <summary>Tipo de reacción (valor almacenado).</summary>
public enum ReactionType : byte
{
    Applause = 1,
    Cheer = 2,
    Fire = 3,
    Party = 4
}

/// <summary>
/// Reacción de <see cref="UserId"/> a una publicación: como mucho una por persona y publicación (clave). La FK a la
/// publicación tiene cascada; la FK a la cuenta no (dos rutas de cascada en SQL Server), así que las reacciones de
/// una cuenta se borran a mano al eliminarla (<c>ISharingService.DeleteSharingDataAsync</c>).
/// </summary>
public sealed class PostReaction
{
    public Guid PostId { get; set; }

    public SharedPost? Post { get; set; }

    public Guid UserId { get; set; }

    public AppUser? User { get; set; }

    public ReactionType Type { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
