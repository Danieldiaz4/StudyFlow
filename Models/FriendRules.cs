using System.Globalization;
using System.Text;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary>Nombres de campo de los errores de validación de amistades (los mismos que usa la API en <c>errors</c>).</summary>
public static class FriendFields
{
    public const string Code = "code";
    /// <summary>Motivo de un reporte.</summary>
    public const string Reason = "reason";
    /// <summary>Comentario de un reporte.</summary>
    public const string Comment = "comment";
}

/// <summary>Reglas del contrato de invitaciones, comprobadas en local antes de llamar al servidor.</summary>
public static class FriendRules
{
    public const int InvitationCodeLength = 8;

    /// <summary>Quita espacios y guiones y pasa a mayúsculas: «abcd-efgh », «ABCD EFGH» → «ABCDEFGH».</summary>
    public static string NormalizeInvitationCode(string? code)
    {
        if (string.IsNullOrEmpty(code)) return string.Empty;
        var builder = new StringBuilder(code.Length);
        foreach (var c in code)
        {
            if (char.IsWhiteSpace(c) || c == '-') continue;
            builder.Append(char.ToUpperInvariant(c));
        }
        return builder.ToString();
    }

    /// <summary>
    /// Caracteres que usa el servidor al generar códigos (el mismo alfabeto que <c>InvitationCode.Alphabet</c> de la API):
    /// sin 0, 1, O, I ni L para que no se confundan al copiarlos a mano.
    /// </summary>
    public const string InvitationCodeAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string InvitationCodeAmbiguousMessage => AppResources.FriendRules_InvitationCodeAmbiguous;

    /// <summary>Mensaje de error o null. Espera el código ya normalizado: 8 caracteres de <see cref="InvitationCodeAlphabet"/>.</summary>
    public static string? ValidateInvitationCode(string normalizedCode)
    {
        if (string.IsNullOrEmpty(normalizedCode)) return AppResources.FriendRules_InvitationCodeRequired;
        if (normalizedCode.Length != InvitationCodeLength || !normalizedCode.All(char.IsAsciiLetterOrDigit))
            return string.Format(CultureInfo.CurrentCulture, AppResources.FriendRules_InvitationCodeLength, InvitationCodeLength);
        if (!normalizedCode.All(c => InvitationCodeAlphabet.Contains(c, StringComparison.Ordinal)))
            return InvitationCodeAmbiguousMessage;
        return null;
    }

    /// <summary>Código para mostrar en dos bloques («ABCD-EFGH»); si no tiene la longitud esperada, sin cambios.</summary>
    public static string FormatInvitationCode(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length == InvitationCodeLength ? $"{code[..4]}-{code[4..]}" : code;
    }
}
