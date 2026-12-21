using System.Net.Mail;
using Microsoft.Extensions.Options;

namespace StudyFlow.Api.Options;

/// <summary>Seguridad de la conexión SMTP.</summary>
public enum SmtpSecurity
{
    /// <summary>Conexión en claro que se eleva a TLS con <c>STARTTLS</c> (obligatorio). Puerto habitual 587.</summary>
    StartTls,

    /// <summary>TLS desde el primer byte. Puerto habitual 465.</summary>
    SslOnConnect,

    /// <summary>Sin cifrado: solo para servidores locales de prueba; fuera de <c>Development</c> la API no arranca.</summary>
    None
}

/// <summary>
/// Envío de correo (sección <c>Email</c>). Con <c>Smtp:Host</c> se envía por SMTP (MailKit) y
/// <see cref="FromAddress"/> es obligatoria; sin él, los correos solo se registran (ver <c>LogOnlyEmailSender</c>).
/// En Azure, la contraseña va como secreto: <c>Email__Smtp__Password</c>.
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";
    public const string DefaultFromName = "StudyFlow";

    public string? FromAddress { get; set; }

    public string FromName { get; set; } = DefaultFromName;

    public SmtpOptions Smtp { get; set; } = new();

    /// <summary>Si hay servidor SMTP configurado.</summary>
    public bool HasSmtpHost => !string.IsNullOrWhiteSpace(Smtp.Host);
}

/// <summary>Servidor SMTP (sección <c>Email:Smtp</c>).</summary>
public sealed class SmtpOptions
{
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;

    /// <summary>Opcional: sin usuario no se autentica.</summary>
    public string? UserName { get; set; }

    /// <summary><b>Secreto.</b></summary>
    public string? Password { get; set; }
}

/// <summary>Valida al arrancar que la configuración de correo es utilizable.</summary>
internal sealed class EmailOptionsValidator(IHostEnvironment environment) : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        var failures = new List<string>();

        if (options.HasSmtpHost && string.IsNullOrWhiteSpace(options.FromAddress))
        {
            failures.Add("Falta 'Email:FromAddress': es obligatoria cuando 'Email:Smtp:Host' tiene valor.");
        }
        else if (!string.IsNullOrWhiteSpace(options.FromAddress) && !IsValidAddress(options.FromAddress))
        {
            failures.Add("'Email:FromAddress' no es una dirección de correo válida.");
        }

        if (options.Smtp.Port is < 1 or > 65535)
        {
            failures.Add("'Email:Smtp:Port' debe estar entre 1 y 65535.");
        }

        if (options.Smtp.Security == SmtpSecurity.None && !environment.IsDevelopment())
        {
            failures.Add(
                $"'Email:Smtp:Security' = None (sin cifrado) solo se admite en Development, no en '{environment.EnvironmentName}'. Usa StartTls o SslOnConnect.");
        }

        if (!Enum.IsDefined(options.Smtp.Security))
        {
            failures.Add("'Email:Smtp:Security' debe ser StartTls, SslOnConnect o None.");
        }

        if (!string.IsNullOrEmpty(options.Smtp.UserName) && string.IsNullOrEmpty(options.Smtp.Password))
        {
            failures.Add("Falta 'Email:Smtp:Password' (secreto, p. ej. 'Email__Smtp__Password') para 'Email:Smtp:UserName'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsValidAddress(string address) =>
        MailAddress.TryCreate(address.Trim(), out var parsed) && parsed.Address == address.Trim();
}
