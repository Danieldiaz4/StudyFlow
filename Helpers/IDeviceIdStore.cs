namespace StudyFlow.Helpers;

/// <summary>
/// Guarda el identificador aleatorio de este dispositivo (retos: <c>PUT /challenges/{id}/contributions/{deviceId}</c>)
/// fuera de las copias de seguridad y de las transferencias entre dispositivos: si dos dispositivos compartieran el id,
/// cada uno sustituiría las contribuciones del otro. Perder el valor es inocuo (el servidor deduplica por sesión): quien
/// lo usa genera uno nuevo si falta.
/// <para>
/// Implementaciones: <see cref="StudyFlow.Services.PreferencesDeviceIdStore"/> (Android, Windows y respaldo) y
/// <c>Platforms/iOS/Helpers/DeviceIdStore</c> (archivo excluido de la copia de iCloud).
/// </para>
/// </summary>
public interface IDeviceIdStore
{
    /// <summary>Valor guardado o null si no hay ninguno. Puede lanzar si el almacenamiento falla.</summary>
    string? Read();

    /// <summary>Guarda <paramref name="value"/>. Puede lanzar si el almacenamiento falla.</summary>
    void Write(string value);
}
