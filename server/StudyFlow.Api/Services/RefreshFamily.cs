namespace StudyFlow.Api.Services;

/// <summary>
/// Identificadores de familia de sesiones. Son UUID v7, cuyo prefijo de 48 bits es el instante de creación
/// en milisegundos Unix: la antigüedad de la familia se deriva del propio identificador, sin columna extra
/// y aunque la limpieza haya borrado las primeras sesiones de la familia.
/// </summary>
internal static class RefreshFamily
{
    private const int Version7 = 7;

    public static Guid NewId(DateTime createdAtUtc) =>
        Guid.CreateVersion7(new DateTimeOffset(DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc)));

    /// <summary>Instante de creación (UTC, precisión de milisegundos) o <c>null</c> si no es un UUID v7.</summary>
    public static DateTime? TryGetCreatedAtUtc(Guid familyId)
    {
        if (familyId.Version != Version7)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[16];
        if (!familyId.TryWriteBytes(bytes, bigEndian: true, out _))
        {
            return null;
        }

        long unixMilliseconds = 0;
        for (var i = 0; i < 6; i++)
        {
            unixMilliseconds = (unixMilliseconds << 8) | bytes[i];
        }

        return DateTime.UnixEpoch.AddMilliseconds(unixMilliseconds);
    }
}
