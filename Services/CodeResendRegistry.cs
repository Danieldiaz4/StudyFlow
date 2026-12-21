using System.Collections.Concurrent;

namespace StudyFlow.Services;

/// <summary>
/// Hora hasta la que no se puede pedir otro código por correo, por correo o cuenta y finalidad (la misma espera de 60 s
/// que aplica el servidor). Singleton y solo en memoria: así la cuenta atrás no se pierde al salir de «Recuperar la
/// contraseña» o de «Cuenta» y volver, y nunca se afirma haber enviado un código que el servidor no va a enviar. Al cerrar
/// la app se olvida (como mucho, se permite pedir un código que el servidor ignorará).
/// </summary>
public sealed class CodeResendRegistry
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _endsAtUtc = new(StringComparer.Ordinal);

    /// <summary>Clave de la recuperación de la contraseña (el correo, sin distinguir mayúsculas).</summary>
    public static string PasswordResetKey(string email) => "reset:" + email.Trim().ToUpperInvariant();

    /// <summary>Clave de la confirmación del correo de una cuenta.</summary>
    public static string EmailConfirmationKey(Guid accountId) => "confirm:" + accountId.ToString("N");

    public DateTimeOffset? GetEnd(string key) => _endsAtUtc.TryGetValue(key, out var end) ? end : null;

    public void SetEnd(string key, DateTimeOffset endsAtUtc) => _endsAtUtc[key] = endsAtUtc;
}
