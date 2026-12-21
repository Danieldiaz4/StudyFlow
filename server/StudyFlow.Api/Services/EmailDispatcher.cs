using System.Globalization;
using System.Net.Sockets;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace StudyFlow.Api.Services;

/// <summary>Esperas entre intentos de envío de <see cref="EmailDispatcher"/> (sustituible en los tests).</summary>
public sealed class EmailRetryPolicy(IReadOnlyList<TimeSpan> delays)
{
    /// <summary>Tres intentos: espera de 2 s tras el primer fallo y de 8 s tras el segundo.</summary>
    public static EmailRetryPolicy Default { get; } = new([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)]);

    /// <summary>Esperas entre intentos: los intentos totales son una más.</summary>
    public IReadOnlyList<TimeSpan> Delays { get; } = delays;

    public int MaxAttempts => Delays.Count + 1;
}

/// <summary>
/// Lee <see cref="EmailOutbox"/> y envía cada correo con <see cref="IEmailSender"/>, con
/// <see cref="EmailRetryPolicy.MaxAttempts"/> intentos y espera creciente. Un fallo nunca detiene el servicio
/// (por defecto, una excepción no controlada en un <see cref="BackgroundService"/> para el host). Nunca registra
/// el destinatario, el código ni el cuerpo: de un fallo solo se registran el tipo de la excepción y, si es de SMTP,
/// sus códigos. Ni <c>Message</c> ni la excepción: una <see cref="SmtpCommandException"/> puede llevar el destinatario
/// en el mensaje o en <c>Mailbox</c>.
/// </summary>
public sealed partial class EmailDispatcher(
    EmailOutbox outbox,
    IEmailSender sender,
    EmailRetryPolicy retryPolicy,
    TimeProvider timeProvider,
    ILogger<EmailDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in outbox.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await SendWithRetriesAsync(message, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>Devuelve si el correo se envió. Solo propaga la cancelación por parada del host.</summary>
    internal async Task<bool> SendWithRetriesAsync(EmailMessage message, CancellationToken stoppingToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await sender.SendAsync(message, stoppingToken).ConfigureAwait(false);
                LogSent(attempt);
                return true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Cualquier fallo del proveedor (red, autenticación, rechazo) nunca tumba el host. Los rechazos
                // permanentes (5xx, remitente o destinatario no aceptados) no se reintentan: fallarían igual.
                var (type, smtpCodes) = DescribeFailure(ex);
                if (IsPermanent(ex))
                {
                    LogPermanentFailure(attempt, type, smtpCodes);
                    return false;
                }

                if (attempt >= retryPolicy.MaxAttempts)
                {
                    LogGaveUp(attempt, type, smtpCodes);
                    return false;
                }

                LogAttemptFailed(attempt, type, smtpCodes);
            }

            await Task.Delay(retryPolicy.Delays[attempt - 1], timeProvider, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>Rechazo SMTP que no cambia al reintentar: código 5xx o remitente o destinatario no aceptados.</summary>
    internal static bool IsPermanent(Exception exception) =>
        exception is SmtpCommandException smtp
        && ((int)smtp.StatusCode is >= 500 and < 600
            || smtp.ErrorCode is SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.SenderNotAccepted);

    /// <summary>
    /// Tipo de la excepción y, como mucho, sus códigos: <c>ErrorCode</c> y <c>StatusCode</c> en un rechazo SMTP y
    /// <c>SocketErrorCode</c> en un fallo de red. De <see cref="AuthenticationException"/> y
    /// <see cref="SslHandshakeException"/>, solo el tipo (sus mensajes pueden llevar el servidor o el usuario).
    /// </summary>
    internal static (string Type, string SmtpCodes) DescribeFailure(Exception exception) => exception switch
    {
        SmtpCommandException smtp => (
            smtp.GetType().Name,
            string.Create(CultureInfo.InvariantCulture, $"{smtp.ErrorCode} {(int)smtp.StatusCode}")),
        SmtpProtocolException => (exception.GetType().Name, "protocolo"),
        SocketException socket => (socket.GetType().Name, socket.SocketErrorCode.ToString()),
        _ => (exception.GetType().Name, "-")
    };

    [LoggerMessage(Level = LogLevel.Debug, Message = "Correo enviado (intento {Attempt}).")]
    private partial void LogSent(int attempt);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Falló el envío de un correo (intento {Attempt}): {ExceptionType}, códigos {SmtpCodes}; se reintenta.")]
    private partial void LogAttemptFailed(int attempt, string exceptionType, string smtpCodes);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Correo rechazado de forma permanente (intento {Attempt}: {ExceptionType}, códigos {SmtpCodes}); no se reintenta.")]
    private partial void LogPermanentFailure(int attempt, string exceptionType, string smtpCodes);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "No se pudo enviar un correo tras {Attempts} intentos ({ExceptionType}, códigos {SmtpCodes}); se descarta.")]
    private partial void LogGaveUp(int attempts, string exceptionType, string smtpCodes);
}
