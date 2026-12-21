namespace StudyFlow.Api.Options;

/// <summary>
/// Límite adicional por IP de cliente (IPv4 por dirección, IPv6 por /64) para endpoints autenticados que
/// ya tienen un límite por cuenta. Se encadena con él (ambos deben permitir la petición) para que crear
/// cuentas nuevas no permita eludir el límite por cuenta. Opciones con nombre:
/// <c>POST /friend-requests</c> usa <see cref="FriendRequestsName"/> (sección <c>RateLimiting:FriendRequestsByIp</c>).
/// </summary>
public sealed class IpRateLimitOptions
{
    /// <summary>Nombre de opciones (y prefijo del cubo) del límite por IP de <c>POST /friend-requests</c>.</summary>
    public const string FriendRequestsName = "ip-friend-requests";
    public const string FriendRequestsSectionName = "RateLimiting:FriendRequestsByIp";

    public bool Enabled { get; set; } = true;
    public int PermitLimit { get; set; } = 30;
    public int WindowSeconds { get; set; } = 60;
}
