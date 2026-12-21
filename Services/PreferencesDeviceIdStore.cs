using StudyFlow.Helpers;

namespace StudyFlow.Services;

/// <summary>
/// <see cref="IDeviceIdStore"/> sobre <see cref="IPreferences"/> con un almacén propio (<see cref="SharedName"/>).
/// <list type="bullet">
/// <item>Android: archivo <c>shared_prefs/studyflow.device.xml</c>, excluido en <c>auto_backup_rules.xml</c> y
/// <c>data_extraction_rules.xml</c> (copia en la nube y transferencia entre dispositivos).</item>
/// <item>Windows: contenedor de <c>LocalSettings</c> (no se sincroniza entre equipos, a diferencia de <c>RoamingSettings</c>).</item>
/// <item>Respaldo de otras plataformas (Mac Catalyst): mismo comportamiento que <see cref="IPreferences"/>.</item>
/// </list>
/// </summary>
public sealed class PreferencesDeviceIdStore(IPreferences preferences) : IDeviceIdStore
{
    /// <summary>Nombre del almacén; en Android, el archivo <c>studyflow.device.xml</c> excluido de las copias.</summary>
    public const string SharedName = "studyflow.device";

    /// <summary>Clave del GUID dentro de <see cref="SharedName"/>.</summary>
    public const string Key = "challenges.device_id";

    private readonly IPreferences _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));

    public string? Read() => _preferences.Get<string?>(Key, null, SharedName);

    public void Write(string value) => _preferences.Set(Key, value, SharedName);
}
