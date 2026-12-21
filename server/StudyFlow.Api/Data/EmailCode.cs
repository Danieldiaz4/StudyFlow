namespace StudyFlow.Api.Data;

/// <summary>Finalidad de un código de un solo uso enviado por correo (se guarda como entero).</summary>
public enum EmailCodePurpose
{
    /// <summary>Recuperar la contraseña (<c>POST /auth/password-reset</c>).</summary>
    PasswordReset = 1,

    /// <summary>Confirmar el correo (<c>POST /me/email-confirmation</c>).</summary>
    EmailConfirmation = 2
}

/// <summary>
/// Código de 6 dígitos de una cuenta para una finalidad, con los contadores de su ventana de 1 h. Como mucho hay una
/// fila por cuenta y finalidad (índice único): pedir otro código sustituye el hash pero conserva la ventana. Solo se
/// guarda el hash SHA-256 (hex en minúsculas) de <c>"{purpose}:{accountId}:{code}"</c>. Un código caducado o agotado
/// queda inservible pero la fila se conserva hasta que termina la ventana (si no, se perderían los contadores); se
/// borra al usarse con éxito, al cambiar la contraseña y al eliminar la cuenta.
/// </summary>
public sealed class EmailCode
{
    public const int CodeHashLength = 64;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public AppUser? User { get; set; }

    public EmailCodePurpose Purpose { get; set; }

    public string CodeHash { get; set; } = string.Empty;

    /// <summary>Hora del último envío: marca la espera entre envíos.</summary>
    public DateTime CreatedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Intentos consumidos por el código actual; al llegar al máximo queda inservible.</summary>
    public int FailedAttempts { get; set; }

    /// <summary>Primer envío de la ventana de 1 h vigente.</summary>
    public DateTime WindowStartedAtUtc { get; set; }

    /// <summary>Envíos dentro de la ventana (incluido el primero).</summary>
    public int WindowSendCount { get; set; }

    /// <summary>Intentos fallidos acumulados en la ventana: un reenvío no los reinicia.</summary>
    public int WindowFailedAttempts { get; set; }
}
