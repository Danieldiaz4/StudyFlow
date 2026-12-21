using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StudyFlow.Helpers;

/// <summary>
/// Id determinista de una publicación social (contrato de la etapa 3): los 16 primeros bytes de
/// <c>SHA-256(UTF-8(clave))</c> con los bits de versión y variante de un GUID v8, aplicados sobre el orden de bytes de
/// <c>new Guid(bytes)</c>. Un reintento o un segundo dispositivo de la misma cuenta obtienen el mismo Id.
/// </summary>
public static class SocialPostId
{
    /// <summary>Clave <c>{accountId:D}|achievement|{achievementId}</c>.</summary>
    public static Guid ForAchievement(Guid accountId, string achievementId)
    {
        ArgumentException.ThrowIfNullOrEmpty(achievementId);
        return FromKey($"{accountId:D}|achievement|{achievementId}");
    }

    /// <summary>Clave <c>{accountId:D}|weekly-goal|{weekStart:yyyy-MM-dd}</c> (lunes local de la semana).</summary>
    public static Guid ForWeeklyGoal(Guid accountId, DateOnly weekStart) =>
        FromKey($"{accountId:D}|weekly-goal|{weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    /// <summary>GUID v8 a partir de la clave. Público para poder comprobar la fórmula con vectores fijos.</summary>
    public static Guid FromKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
        var bytes = hash[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}
