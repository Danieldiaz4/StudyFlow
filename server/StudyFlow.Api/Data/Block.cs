namespace StudyFlow.Api.Data;

/// <summary>
/// Bloqueo de <see cref="BlockerId"/> sobre <see cref="BlockedId"/>. La clave es la pareja dirigida: como mucho
/// una fila por sentido. Mientras exista un bloqueo en cualquier sentido no puede haber solicitudes ni amistad
/// entre las dos cuentas. Desbloquear borra la fila y no restaura nada.
/// </summary>
public sealed class Block
{
    public Guid BlockerId { get; set; }

    public AppUser? Blocker { get; set; }

    public Guid BlockedId { get; set; }

    public AppUser? Blocked { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
