namespace StudyFlow.Api.Data;

/// <summary>
/// Amistad aceptada entre dos cuentas. La clave es la pareja ordenada (<see cref="AccountPair"/>):
/// una sola fila por pareja, sea quien sea el que invitó.
/// </summary>
public sealed class Friendship
{
    public Guid UserLowId { get; set; }

    public AppUser? UserLow { get; set; }

    public Guid UserHighId { get; set; }

    public AppUser? UserHigh { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
