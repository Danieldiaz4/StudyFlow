namespace StudyFlow.Api.Data;

/// <summary>
/// Código de invitación activo de una cuenta. La clave es la cuenta: como mucho existe una fila por cuenta,
/// así que es imposible tener dos códigos activos. Regenerar sustituye el hash; revocar borra la fila.
/// Solo se guarda el hash SHA-256 del código normalizado.
/// </summary>
public sealed class Invitation
{
    public const int CodeHashLength = 32;

    public Guid OwnerId { get; set; }

    public AppUser? Owner { get; set; }

    public byte[] CodeHash { get; set; } = [];

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }
}
