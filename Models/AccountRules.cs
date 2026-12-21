using System.Globalization;
using StudyFlow.Resources.Strings;

namespace StudyFlow.Models;

/// <summary>Nombres de campo de los errores de validación (los mismos que usa la API en <c>errors</c>).</summary>
public static class AccountFields
{
    public const string Email = "email";
    public const string Password = "password";
    public const string DisplayName = "displayName";
    /// <summary>Código de 6 dígitos de la recuperación de la contraseña o de la confirmación del correo.</summary>
    public const string Code = "code";
    /// <summary>Contraseña nueva al recuperar el acceso.</summary>
    public const string NewPassword = "newPassword";
}

/// <summary>Reglas del contrato de cuentas, comprobadas en local antes de llamar al servidor.</summary>
public static class AccountRules
{
    public const int EmailMaxLength = 254;
    public const int PasswordMinLength = 8;
    public const int PasswordMaxLength = 128;
    public const int DisplayNameMaxLength = 30;
    public const int CodeLength = 6;

    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim();

    /// <summary>Quita los espacios (también los intermedios, p. ej. «123 456») del código escrito.</summary>
    public static string NormalizeCode(string? code) =>
        string.Concat((code ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    /// <summary>Mensaje de error o null. Espera el código ya normalizado: exactamente 6 dígitos ASCII.</summary>
    public static string? ValidateCode(string code)
    {
        if (code.Length == 0) return AppResources.AccountRules_CodeRequired;
        if (code.Length != CodeLength || !code.All(char.IsAsciiDigit)) return string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_CodeLength, CodeLength);
        return null;
    }

    public static string NormalizeDisplayName(string? displayName) => (displayName ?? string.Empty).Trim();

    /// <summary>Mensaje de error o null. Espera el email ya normalizado.</summary>
    public static string? ValidateEmail(string email)
    {
        if (email.Length == 0) return AppResources.AccountRules_EmailRequired;
        if (email.Length > EmailMaxLength) return string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_EmailTooLong, EmailMaxLength);
        // Misma comprobación que EmailAddressAttribute: una sola @, ni al principio ni al final.
        var at = email.IndexOf('@');
        if (at <= 0 || at == email.Length - 1 || email.IndexOf('@', at + 1) >= 0 || email.Any(char.IsWhiteSpace))
            return AppResources.AccountRules_EmailInvalid;
        return null;
    }

    /// <summary>Mensaje de error o null. La contraseña no se recorta ni tiene reglas de composición.</summary>
    public static string? ValidatePassword(string? password)
    {
        var length = password?.Length ?? 0;
        if (length < PasswordMinLength) return string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_PasswordTooShort, PasswordMinLength);
        if (length > PasswordMaxLength) return string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_PasswordTooLong, PasswordMaxLength);
        return null;
    }

    /// <summary>Mensaje de error o null. Espera el nombre ya normalizado; cuenta elementos de texto Unicode.</summary>
    public static string? ValidateDisplayName(string displayName)
    {
        if (displayName.Length == 0) return AppResources.AccountRules_DisplayNameRequired;
        if (new StringInfo(displayName).LengthInTextElements > DisplayNameMaxLength)
            return string.Format(CultureInfo.CurrentCulture, AppResources.AccountRules_DisplayNameTooLong, DisplayNameMaxLength);
        return null;
    }
}
