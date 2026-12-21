using System.Buffers.Binary;
using System.Buffers.Text;

namespace StudyFlow.Api.Services;

/// <summary>
/// Posición en la actividad: la última publicación entregada, por <c>(CreatedAtUtc, Id)</c>. Se transmite como
/// texto opaco: Base64Url de 1 byte de versión, 8 bytes de ticks (big-endian) y los 16 bytes del Id.
/// </summary>
public readonly record struct FeedCursor(DateTime CreatedAtUtc, Guid Id)
{
    private const byte Version = 1;
    private const int Length = 1 + sizeof(long) + 16;

    /// <summary>Longitud máxima del texto que se intenta decodificar (el válido mide 34 caracteres).</summary>
    private const int MaxTextLength = 64;

    public string Encode()
    {
        Span<byte> bytes = stackalloc byte[Length];
        bytes[0] = Version;
        BinaryPrimitives.WriteInt64BigEndian(bytes[1..], CreatedAtUtc.Ticks);
        Id.TryWriteBytes(bytes[(1 + sizeof(long))..]);
        return Base64Url.EncodeToString(bytes);
    }

    public static bool TryDecode(string? text, out FeedCursor cursor)
    {
        cursor = default;
        if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength)
        {
            return false;
        }

        // TryDecodeFromChars lanza FormatException ante caracteres no válidos: se comprueba antes.
        if (!Base64Url.IsValid(text, out var decodedLength) || decodedLength != Length)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[Length];
        if (!Base64Url.TryDecodeFromChars(text, bytes, out var written) || written != Length || bytes[0] != Version)
        {
            return false;
        }

        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes[1..]);
        if (ticks is < 0 || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        var id = new Guid(bytes.Slice(1 + sizeof(long), 16));
        cursor = new FeedCursor(new DateTime(ticks, DateTimeKind.Utc), id);
        return true;
    }
}
