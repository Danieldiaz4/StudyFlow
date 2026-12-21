namespace StudyFlow.Api.Services;

/// <summary>
/// Sustituto sin servidor SMTP (<c>Email:Smtp:Host</c> vacío). En <c>Development</c> escribe el correo completo en el
/// log para ver el código en local; en el resto de entornos solo avisa de que no se ha enviado, sin el contenido.
/// </summary>
public sealed partial class LogOnlyEmailSender(IHostEnvironment environment, ILogger<LogOnlyEmailSender> logger)
    : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (environment.IsDevelopment())
        {
            LogDevelopmentEmail(message.To, message.Subject, message.TextBody);
        }
        else
        {
            LogNotSent();
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "[Solo Development] Correo no enviado (sin SMTP). Para: {To}. Asunto: {Subject}.\n{Body}")]
    private partial void LogDevelopmentEmail(string to, string subject, string body);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "No hay servidor SMTP configurado ('Email:Smtp:Host'): el correo no se ha enviado.")]
    private partial void LogNotSent();
}
