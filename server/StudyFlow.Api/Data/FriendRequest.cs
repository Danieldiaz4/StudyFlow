namespace StudyFlow.Api.Data;

/// <summary>
/// Solicitud de amistad pendiente. Aceptarla, rechazarla o cancelarla borra la fila, así que toda fila
/// está pendiente. <see cref="UserLowId"/>/<see cref="UserHighId"/> guardan la pareja ordenada
/// (<see cref="AccountPair"/>) con un índice único: como mucho una solicitud pendiente por pareja,
/// en cualquier sentido, aunque lleguen peticiones simultáneas.
/// </summary>
public sealed class FriendRequest
{
    public Guid Id { get; set; }

    public Guid SenderId { get; set; }

    public AppUser? Sender { get; set; }

    public Guid RecipientId { get; set; }

    public AppUser? Recipient { get; set; }

    public Guid UserLowId { get; set; }

    public Guid UserHighId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
