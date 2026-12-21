using MailKit.Net.Smtp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using MimeKit;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>Cola en memoria, <see cref="EmailDispatcher"/> (reintentos) y <see cref="LogOnlyEmailSender"/>.</summary>
public sealed class EmailDeliveryTests
{
    private static readonly EmailRetryPolicy NoWait = new([TimeSpan.Zero, TimeSpan.Zero]);

    private static EmailMessage Message(string to = "ana@example.com") =>
        new(to, "Asunto", "Tu código es 123456.");

    [Fact]
    public async Task SendWithRetries_AlwaysFails_GivesUpAfterThreeAttemptsWithoutThrowing()
    {
        var sender = new FlakySender(failures: int.MaxValue);
        var logger = new ListLogger<EmailDispatcher>();
        var dispatcher = CreateDispatcher(new EmailOutbox(new ListLogger<EmailOutbox>()), sender, logger);

        var sent = await dispatcher.SendWithRetriesAsync(Message(), TestContext.Current.CancellationToken);

        Assert.False(sent);
        Assert.Equal(3, sender.Attempts);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.All(logger.Entries, e =>
        {
            Assert.DoesNotContain("123456", e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("ana@example.com", e.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task SendWithRetries_PermanentRejectionWithRecipient_NotRetriedAndLogsOnlyTypeAndCodes()
    {
        const string victim = "victima.secreta@example.com";
        var sender = new ThrowingSender(() => new SmtpCommandException(
            SmtpErrorCode.RecipientNotAccepted,
            SmtpStatusCode.MailboxUnavailable,
            new MailboxAddress(string.Empty, victim),
            $"5.1.1 <{victim}>: Recipient address rejected"));
        var logger = new ListLogger<EmailDispatcher>();
        var dispatcher = CreateDispatcher(new EmailOutbox(new ListLogger<EmailOutbox>()), sender, logger);

        var sent = await dispatcher.SendWithRetriesAsync(Message(victim), TestContext.Current.CancellationToken);

        Assert.False(sent);
        Assert.Equal(1, sender.Attempts);
        Assert.Single(logger.Entries);
        Assert.All(logger.Entries, e =>
        {
            Assert.DoesNotContain(victim, e.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Recipient address rejected", e.Message, StringComparison.Ordinal);
            Assert.Null(e.Exception);
            Assert.Contains("SmtpCommandException", e.Message, StringComparison.Ordinal);
            Assert.Contains("RecipientNotAccepted 550", e.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Dispatcher_FailedMessage_KeepsRunningAndSendsTheNextOne()
    {
        var outbox = new EmailOutbox(new ListLogger<EmailOutbox>());
        var sender = new FlakySender(failures: 0, failFor: "falla@example.com");
        using var dispatcher = CreateDispatcher(outbox, sender, new ListLogger<EmailDispatcher>());
        await dispatcher.StartAsync(TestContext.Current.CancellationToken);

        outbox.TryEnqueue(Message("falla@example.com"));
        outbox.TryEnqueue(Message("bien@example.com"));

        var delivered = await sender.Delivered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("bien@example.com", delivered.To);
        Assert.Equal(3 + 1, sender.Attempts);
        await dispatcher.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task LogOnlySender_Production_LogsWarningWithoutContent()
    {
        var logger = new ListLogger<LogOnlyEmailSender>();
        var sender = new LogOnlyEmailSender(Environment(Environments.Production), logger);

        await sender.SendAsync(Message(), TestContext.Current.CancellationToken);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.DoesNotContain("123456", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ana@example.com", entry.Message, StringComparison.Ordinal);
    }

    private static EmailDispatcher CreateDispatcher(EmailOutbox outbox, IEmailSender sender, ILogger<EmailDispatcher> logger) =>
        new(outbox, sender, NoWait, TimeProvider.System, logger);

    private static HostingEnvironment Environment(string name) => new() { EnvironmentName = name };

    /// <summary>Siempre lanza la excepción que fabrica <c>create</c>.</summary>
    private sealed class ThrowingSender(Func<Exception> create) : IEmailSender
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attempts);
            throw create();
        }
    }

    /// <summary>Falla las primeras <c>failures</c> veces (o siempre para <c>failFor</c>) y después envía.</summary>
    private sealed class FlakySender(int failures, string? failFor = null) : IEmailSender
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public TaskCompletionSource<EmailMessage> Delivered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            var attempt = Interlocked.Increment(ref _attempts);
            if (attempt <= failures || message.To == failFor)
            {
                throw new InvalidOperationException("SMTP caído (simulado).");
            }

            Delivered.TrySetResult(message);
            return Task.CompletedTask;
        }
    }
}
