using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

/// <summary>
/// Envío por SMTP con MailKit (cualquier proveedor: Brevo, el de un dominio propio…). Abre una conexión por correo:
/// el volumen es bajo (códigos de un solo uso) y así no hay conexiones caducadas que gestionar.
/// </summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var email = options.Value;
        var smtp = email.Smtp;

        using var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(
            string.IsNullOrWhiteSpace(email.FromName) ? EmailOptions.DefaultFromName : email.FromName,
            email.FromAddress ?? throw new InvalidOperationException("Falta 'Email:FromAddress'.")));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.TextBody };

        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        var host = smtp.Host ?? throw new InvalidOperationException("Falta 'Email:Smtp:Host'.");
        await client.ConnectAsync(host, smtp.Port, ToSocketOptions(smtp.Security), cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrEmpty(smtp.UserName))
        {
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken)
                .ConfigureAwait(false);
        }

        await client.SendAsync(new SmtpSendRequest(mime), cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
    }

    private static SecureSocketOptions ToSocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.None => SecureSocketOptions.None,
        _ => throw new InvalidOperationException($"Seguridad SMTP no soportada: {security}.")
    };
}
