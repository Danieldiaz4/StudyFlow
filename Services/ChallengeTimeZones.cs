using System.Globalization;

namespace StudyFlow.Services;

/// <summary>
/// Identificador IANA de una zona horaria, como lo exige la API de retos (<c>timeZoneId</c>). Android e iOS ya usan ids
/// IANA; en Windows el id es de Windows («Romance Standard Time») y se convierte con
/// <see cref="TimeZoneInfo.TryConvertWindowsIdToIanaId(string, out string?)"/>. La zona sale de
/// <see cref="TimeProvider.LocalTimeZone"/>, así que en las pruebas basta con un <see cref="TimeProvider"/> falso.
/// </summary>
public static class ChallengeTimeZones
{
    /// <summary>
    /// Id IANA de <paramref name="zone"/>, o null si no tiene equivalente conocido. En Windows usa la región del sistema
    /// (<see cref="RegionInfo.CurrentRegion"/>) para elegir la zona concreta («Europe/Madrid» y no «Europe/Paris»).
    /// </summary>
    public static string? ToIanaId(TimeZoneInfo zone) => ToIanaId(zone, RegionInfo.CurrentRegion.TwoLetterISORegionName);

    /// <summary>Como <see cref="ToIanaId(TimeZoneInfo)"/> con la región indicada (código ISO de dos letras o null).</summary>
    internal static string? ToIanaId(TimeZoneInfo zone, string? region)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (zone.HasIanaId) return zone.Id;
        if (!string.IsNullOrEmpty(region) &&
            TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, region, out var regional) && !string.IsNullOrEmpty(regional))
            return regional;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) && !string.IsNullOrEmpty(iana)) return iana;
        // Zonas personalizadas o plataformas que no marcan HasIanaId pero cuyo id ya es IANA.
        return TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out _) ? zone.Id : null;
    }
}
