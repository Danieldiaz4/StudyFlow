using System.Threading.Channels;

namespace StudyFlow.Api.Services;

/// <summary>Correo de texto plano listo para enviar.</summary>
public sealed record EmailMessage(string To, string Subject, string TextBody)
{
    /// <summary>Sin el cuerpo ni el destinatario: el cuerpo lleva el código y nunca debe acabar en un log.</summary>
    public override string ToString() => $"EmailMessage {{ Subject = {Subject} }}";
}

/// <summary>Envía un correo (SMTP o solo registro, según la configuración).</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Cola de correos pendientes. Los endpoints solo encolan: la respuesta no espera al SMTP ni revela, por su
/// duración, si la cuenta existe. El envío lo hace <see cref="EmailDispatcher"/>.
/// </summary>
public interface IEmailOutbox
{
    /// <summary>Encola sin esperar. Devuelve <c>false</c> si la cola está llena (el correo se descarta).</summary>
    bool TryEnqueue(EmailMessage message);
}

/// <summary>Cola en memoria acotada a <see cref="Capacity"/> mensajes. Lo pendiente se pierde al reiniciar.</summary>
public sealed partial class EmailOutbox(ILogger<EmailOutbox> logger) : IEmailOutbox
{
    public const int Capacity = 200;

    private readonly Channel<EmailMessage> _channel = Channel.CreateBounded<EmailMessage>(
        new BoundedChannelOptions(Capacity)
        {
            // Con Wait, TryWrite devuelve false si está llena (no bloquea ni descarta otro mensaje en silencio).
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    internal ChannelReader<EmailMessage> Reader => _channel.Reader;

    public bool TryEnqueue(EmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_channel.Writer.TryWrite(message))
        {
            return true;
        }

        LogOutboxFull(Capacity);
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "La cola de correo está llena ({Capacity} mensajes): se descarta un correo.")]
    private partial void LogOutboxFull(int capacity);
}
