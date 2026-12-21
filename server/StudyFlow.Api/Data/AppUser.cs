using Microsoft.AspNetCore.Identity;

namespace StudyFlow.Api.Data;

/// <summary>Cuenta remota. El email es único; el nombre visible no.</summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public const int DisplayNameMaxStorageLength = 256;

    public string DisplayName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Si es <c>false</c>, el código de invitación de la cuenta no admite canjes (no se borra).</summary>
    public bool AcceptsFriendRequests { get; set; } = true;

    /// <summary>Preferencia de la app: publicar automáticamente los logros nuevos (el servidor solo la guarda).</summary>
    public bool AutoShareAchievements { get; set; }

    /// <summary>Preferencia de la app: publicar automáticamente las metas semanales cumplidas (el servidor solo la guarda).</summary>
    public bool AutoShareWeeklyGoals { get; set; }
}
