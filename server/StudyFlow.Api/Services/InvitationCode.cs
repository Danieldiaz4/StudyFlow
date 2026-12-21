using System.Security.Cryptography;
using System.Text;

namespace StudyFlow.Api.Services;

/// <summary>
/// Códigos de invitación: 8 caracteres de un alfabeto sin caracteres ambiguos (sin 0/O/1/I/L), unos
/// 39 bits de entropía. Se generan con <see cref="RandomNumberGenerator"/> y solo se guarda su hash.
/// </summary>
public static class InvitationCode
{
    public const int Length = 8;

    /// <summary>Tope del texto recibido antes de normalizar (espacios y guiones incluidos).</summary>
    public const int MaxRawLength = 32;

    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string Generate() => RandomNumberGenerator.GetString(Alphabet, Length);

    /// <summary>
    /// Recorta, pasa a mayúsculas y quita espacios y guiones (el cliente puede mostrarlo como <c>ABCD-EFGH</c>).
    /// Devuelve <c>null</c> si el resultado no tiene la forma de un código.
    /// </summary>
    public static string? Normalize(string? raw)
    {
        if (raw is null || raw.Length > MaxRawLength)
        {
            return null;
        }

        var builder = new StringBuilder(Length);
        foreach (var c in raw)
        {
            if (char.IsWhiteSpace(c) || c == '-')
            {
                continue;
            }

            var upper = char.ToUpperInvariant(c);
            if (!Alphabet.Contains(upper, StringComparison.Ordinal))
            {
                return null;
            }

            builder.Append(upper);
        }

        return builder.Length == Length ? builder.ToString() : null;
    }

    /// <summary>SHA-256 del código ya normalizado.</summary>
    public static byte[] Hash(string normalizedCode) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(normalizedCode));
}
