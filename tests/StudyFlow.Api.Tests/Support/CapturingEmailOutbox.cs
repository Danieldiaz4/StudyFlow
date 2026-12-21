using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Sustituye la cola de correo: guarda los mensajes encolados para inspeccionarlos (no envía nada).</summary>
public sealed partial class CapturingEmailOutbox : IEmailOutbox
{
    private readonly ConcurrentQueue<EmailMessage> _messages = new();

    public IReadOnlyList<EmailMessage> Messages => [.. _messages];

    public bool TryEnqueue(EmailMessage message)
    {
        _messages.Enqueue(message);
        return true;
    }

    /// <summary>Mensajes enviados a esa dirección, en orden.</summary>
    public IReadOnlyList<EmailMessage> To(string address) =>
        [.. _messages.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Código de 6 dígitos del último mensaje a esa dirección con ese asunto.</summary>
    public string LastCode(string address, string subject)
    {
        var message = To(address).LastOrDefault(m => m.Subject == subject)
            ?? throw new InvalidOperationException($"No hay ningún correo «{subject}» para {address}.");
        return ExtractCode(message);
    }

    public static string ExtractCode(EmailMessage message) =>
        CodePattern().Match(message.TextBody) is { Success: true } match
            ? match.Value
            : throw new InvalidOperationException("El correo no contiene un código de 6 dígitos.");

    [GeneratedRegex(@"(?<!\d)\d{6}(?!\d)")]
    private static partial Regex CodePattern();
}
