namespace StudyFlow.Api.Data;

/// <summary>
/// Sesión de refresco de un dispositivo. Cada rotación crea una fila nueva de la misma familia
/// (<see cref="FamilyId"/>); solo se guarda el hash SHA-256 del token.
/// </summary>
public sealed class RefreshSession
{
    public const int TokenHashLength = 32;
    public const int SecurityStampDigestLength = 22;
    public const int DeviceNameMaxLength = 64;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public AppUser? User { get; set; }

    public Guid FamilyId { get; set; }

    public byte[] TokenHash { get; set; } = [];

    public string? DeviceName { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>
    /// Resumen del <c>SecurityStamp</c> de la cuenta al crear la sesión (<c>SecurityStampClaim</c>). Si el sello cambia
    /// (contraseña restablecida), la renovación falla aunque la sesión se creara en plena carrera con el cambio.
    /// <c>null</c> (sesiones anteriores a la columna) no renueva.
    /// </summary>
    public string? SecurityStampDigest { get; set; }

    /// <summary>Token de concurrencia: evita que dos renovaciones simultáneas emitan dos sucesores.</summary>
    public DateTime? RevokedAtUtc { get; set; }

    /// <summary>Token de concurrencia: sesión que sustituyó a esta al rotar.</summary>
    public Guid? ReplacedBySessionId { get; set; }
}
