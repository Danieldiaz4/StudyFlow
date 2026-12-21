using Microsoft.Extensions.Logging;

namespace StudyFlow.Services;

/// <summary>
/// <see cref="IPendingRoomLeaveStore"/> sobre <see cref="IPreferences"/>: un texto <c>roomId|accountId</c>. Si las preferencias
/// fallan, se registra y se sigue (en el peor caso el servidor cierra la sala por caducidad).
/// </summary>
public sealed class PreferencesPendingRoomLeaveStore(IPreferences preferences, ILogger<PreferencesPendingRoomLeaveStore> logger)
    : IPendingRoomLeaveStore
{
    public const string Key = "rooms.pending_leave";

    public PendingRoomLeave? Get()
    {
        string? value;
        try
        {
            value = preferences.Get<string?>(Key, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo leer la salida de sala pendiente.");
            return null;
        }
        if (string.IsNullOrEmpty(value)) return null;
        var parts = value.Split('|');
        return parts.Length == 2 && Guid.TryParse(parts[0], out var roomId) && Guid.TryParse(parts[1], out var accountId) &&
               roomId != Guid.Empty && accountId != Guid.Empty
            ? new PendingRoomLeave(roomId, accountId)
            : null;
    }

    public void Set(PendingRoomLeave pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        try
        {
            preferences.Set(Key, $"{pending.RoomId:D}|{pending.AccountId:D}");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo guardar la salida de sala pendiente.");
        }
    }

    public void Clear()
    {
        try
        {
            preferences.Remove(Key);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo borrar la salida de sala pendiente.");
        }
    }
}
