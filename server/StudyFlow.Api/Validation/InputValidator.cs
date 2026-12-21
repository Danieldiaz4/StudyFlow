using System.Buffers;
using System.Globalization;
using System.Net.Mail;
using System.Text;
using StudyFlow.Api.Data;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Validation;

/// <summary>Errores de validación por campo (nombres en camelCase, como en el JSON).</summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool IsValid => _errors.Count == 0;

    public void Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list))
        {
            list = [];
            _errors[field] = list;
        }

        list.Add(message);
    }

    public Dictionary<string, string[]> ToDictionary() =>
        _errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
}

/// <summary>Validación y normalización de la entrada de la API v1.</summary>
public static class InputValidator
{
    public const int EmailMaxLength = 254;
    public const int PasswordMinLength = 8;
    public const int PasswordMaxLength = 128;
    public const int DisplayNameMaxTextElements = 30;
    public const int DeviceNameMaxLength = RefreshSession.DeviceNameMaxLength;
    public const int RefreshTokenMaxLength = 256;

    /// <summary>Recorta y pasa a minúsculas; devuelve <c>null</c> si no es válido.</summary>
    public static string? NormalizeEmail(string? raw, ValidationErrors errors)
    {
        var email = raw?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(email))
        {
            errors.Add("email", "El email es obligatorio.");
            return null;
        }

        if (email.Length > EmailMaxLength)
        {
            errors.Add("email", $"El email no puede superar {EmailMaxLength} caracteres.");
            return null;
        }

        if (!IsValidEmail(email))
        {
            errors.Add("email", "El email no es válido.");
            return null;
        }

        return email;
    }

    /// <summary>
    /// Reglas de alta (8–128 caracteres). <paramref name="field"/> es el nombre del campo en los errores
    /// (<c>newPassword</c> al recuperar la contraseña).
    /// </summary>
    public static string? ValidatePassword(string? password, ValidationErrors errors, string field = "password")
    {
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(field, "La contraseña es obligatoria.");
            return null;
        }

        if (password.Length is < PasswordMinLength or > PasswordMaxLength)
        {
            errors.Add(field, $"La contraseña debe tener entre {PasswordMinLength} y {PasswordMaxLength} caracteres.");
            return null;
        }

        return password;
    }

    /// <summary>
    /// Código de un solo uso enviado por correo: exactamente <see cref="EmailCodes.Length"/> dígitos ASCII (se
    /// ignoran los espacios de los extremos). Un código bien formado pero erróneo lo decide el servicio.
    /// </summary>
    public static string? ValidateEmailCode(string? raw, ValidationErrors errors)
    {
        var code = raw?.Trim();
        if (string.IsNullOrEmpty(code))
        {
            errors.Add("code", "El código es obligatorio.");
            return null;
        }

        if (code.Length != EmailCodes.Length || !code.All(char.IsAsciiDigit))
        {
            errors.Add("code", $"El código debe tener {EmailCodes.Length} dígitos.");
            return null;
        }

        return code;
    }

    /// <summary>Solo comprueba presencia y tamaño (el login no debe revelar las reglas de alta).</summary>
    public static string? RequirePassword(string? password, ValidationErrors errors)
    {
        if (string.IsNullOrEmpty(password))
        {
            errors.Add("password", "La contraseña es obligatoria.");
            return null;
        }

        if (password.Length > PasswordMaxLength)
        {
            errors.Add("password", $"La contraseña no puede superar {PasswordMaxLength} caracteres.");
            return null;
        }

        return password;
    }

    public static string? NormalizeDisplayName(string? raw, ValidationErrors errors)
    {
        var name = raw?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            errors.Add("displayName", "El nombre visible es obligatorio.");
            return null;
        }

        if (name.Any(char.IsControl) || !IsWellFormedUtf16(name))
        {
            errors.Add("displayName", "El nombre visible contiene caracteres no permitidos.");
            return null;
        }

        if (!ContainsVisibleCharacter(name))
        {
            errors.Add("displayName", "El nombre visible debe contener al menos un carácter visible.");
            return null;
        }

        // Se cuentan elementos de texto (grafemas): un emoji compuesto con ZWJ cuenta como uno.
        if (new StringInfo(name).LengthInTextElements > DisplayNameMaxTextElements)
        {
            errors.Add("displayName", $"El nombre visible no puede superar {DisplayNameMaxTextElements} caracteres.");
            return null;
        }

        // Tope defensivo de almacenamiento (unidades UTF-16): solo lo alcanzan grafemas muy compuestos.
        if (name.Length > AppUser.DisplayNameMaxStorageLength)
        {
            errors.Add("displayName",
                "El nombre visible es demasiado largo: usa menos emojis o símbolos compuestos.");
            return null;
        }

        return name;
    }

    /// <summary>Opcional: vacío o solo espacios se trata como ausente.</summary>
    public static string? NormalizeDeviceName(string? raw, ValidationErrors errors)
    {
        var name = raw?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (name.Length > DeviceNameMaxLength)
        {
            errors.Add("deviceName", $"El nombre del dispositivo no puede superar {DeviceNameMaxLength} caracteres.");
            return null;
        }

        return name;
    }

    public static string? RequireRefreshToken(string? token, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            errors.Add("refreshToken", "El token de refresco es obligatorio.");
            return null;
        }

        if (token.Length > RefreshTokenMaxLength)
        {
            errors.Add("refreshToken", "El token de refresco no es válido.");
            return null;
        }

        return token;
    }

    /// <summary>
    /// Normaliza un código de invitación (<see cref="InvitationCode.Normalize"/>). Un formato imposible es 400;
    /// uno bien formado que no existe lo decide el servicio (404 indistinguible).
    /// </summary>
    public static string? NormalizeInvitationCode(string? raw, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            errors.Add("code", "El código de invitación es obligatorio.");
            return null;
        }

        var code = InvitationCode.Normalize(raw);
        if (code is null)
        {
            errors.Add("code", "El código de invitación no es válido.");
        }

        return code;
    }

    public static bool? RequireAcceptsFriendRequests(bool? value, ValidationErrors errors)
    {
        if (value is null)
        {
            errors.Add("acceptsFriendRequests", "El campo acceptsFriendRequests es obligatorio.");
        }

        return value;
    }

    /// <summary>Cuenta de otra persona (bloqueos y reportes): obligatoria y distinta del GUID vacío.</summary>
    public static Guid? RequireAccountId(Guid? accountId, ValidationErrors errors)
    {
        if (accountId is null || accountId == Guid.Empty)
        {
            errors.Add("accountId", "La cuenta es obligatoria.");
            return null;
        }

        return accountId;
    }

    /// <summary>Motivo de reporte de la lista cerrada <see cref="ReportReasons"/> (exacto, en minúsculas).</summary>
    public static string? NormalizeReportReason(string? raw, ValidationErrors errors)
    {
        var reason = raw?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            errors.Add("reason", "El motivo es obligatorio.");
            return null;
        }

        var known = ReportReasons.All.FirstOrDefault(r => string.Equals(r, reason, StringComparison.Ordinal));
        if (known is null)
        {
            errors.Add("reason", $"El motivo no es válido. Valores admitidos: {string.Join(", ", ReportReasons.All)}.");
        }

        return known;
    }

    /// <summary>
    /// Comentario opcional del reporte: se recorta; vacío o solo espacios se trata como ausente, salvo con el
    /// motivo <see cref="ReportReasons.Other"/>, que lo exige. Admite saltos de línea y tabuladores, no otros
    /// caracteres de control. Como mucho <see cref="Report.CommentMaxLength"/> unidades UTF-16 (lo que cabe en la
    /// columna).
    /// </summary>
    public static string? NormalizeReportComment(string? raw, string? reason, ValidationErrors errors)
    {
        var comment = raw?.Trim();
        if (string.IsNullOrEmpty(comment))
        {
            if (string.Equals(reason, ReportReasons.Other, StringComparison.Ordinal))
            {
                errors.Add("comment", "Explica el motivo en el comentario.");
            }

            return null;
        }

        if (comment.Length > Report.CommentMaxLength)
        {
            errors.Add("comment", $"El comentario no puede superar {Report.CommentMaxLength} caracteres.");
            return null;
        }

        if (comment.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) || !IsWellFormedUtf16(comment))
        {
            errors.Add("comment", "El comentario contiene caracteres no permitidos.");
            return null;
        }

        return comment;
    }

    /// <summary>Rechaza surrogates sueltos (UTF-16 mal formado).</summary>
    internal static bool IsWellFormedUtf16(string text)
    {
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var consumed) != OperationStatus.Done)
            {
                return false;
            }

            remaining = remaining[consumed..];
        }

        return true;
    }

    /// <summary>
    /// Al menos un carácter que se dibuja: letra, número, puntuación, símbolo (emojis incluidos) o marca
    /// combinante con espacio propio. No cuentan los separadores, los de formato (U+200B, U+200D, U+200E,
    /// U+2060, U+FEFF, etiquetas…), las marcas sin espacio (selectores de variación) ni los no asignados;
    /// sí se permiten dentro de un nombre que tenga algo visible (emojis con ZWJ o con U+FE0F).
    /// </summary>
    internal static bool ContainsVisibleCharacter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsBlankLookingLetter(rune.Value))
            {
                continue;
            }

            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                case UnicodeCategory.ConnectorPunctuation:
                case UnicodeCategory.DashPunctuation:
                case UnicodeCategory.OpenPunctuation:
                case UnicodeCategory.ClosePunctuation:
                case UnicodeCategory.InitialQuotePunctuation:
                case UnicodeCategory.FinalQuotePunctuation:
                case UnicodeCategory.OtherPunctuation:
                case UnicodeCategory.MathSymbol:
                case UnicodeCategory.CurrencySymbol:
                case UnicodeCategory.ModifierSymbol:
                case UnicodeCategory.OtherSymbol:
                case UnicodeCategory.SpacingCombiningMark:
                    return true;
            }
        }

        return false;
    }

    /// <summary>Caracteres clasificados como letra o símbolo que se dibujan en blanco (rellenos Hangul, Braille vacío, etc.).</summary>
    private static bool IsBlankLookingLetter(int codePoint) =>
        codePoint is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800;

    private static bool IsValidEmail(string email)
    {
        if (email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return false;
        }

        if (!MailAddress.TryCreate(email, out var address)
            || !string.Equals(address.Address, email, StringComparison.Ordinal))
        {
            return false;
        }

        var host = address.Host;
        return host.Contains('.', StringComparison.Ordinal)
            && !host.StartsWith('.')
            && !host.EndsWith('.');
    }
}
