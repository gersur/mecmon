using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Mecmon.Core;
using MimeKit;

namespace Mecmon.Notify;

public static class SmtpEmailSender
{
    public static async Task SendAsync(SmtpConfig config, NotificationContent content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(content);

        var host = config.Host ?? throw new InvalidOperationException("SMTP host is not configured.");
        var from = config.From ?? throw new InvalidOperationException("SMTP From address is not configured.");
        if (config.To.Length == 0)
        {
            throw new InvalidOperationException("SMTP recipients are not configured.");
        }

        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        for (var i = 0; i < config.To.Length; i++)
        {
            message.To.Add(MailboxAddress.Parse(config.To[i]));
        }

        message.Subject = content.Subject;
        message.Body = new TextPart("plain") { Text = content.TextBody };

        using var client = new SmtpClient { Timeout = 15_000 };
        var secureOptions = !config.UseTls
            ? SecureSocketOptions.None
            : config.Port == 465
                ? SecureSocketOptions.SslOnConnect
                : SecureSocketOptions.StartTls;

        await client.ConnectAsync(host, config.Port, secureOptions, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(config.Username))
        {
            await client.AuthenticateAsync(config.Username, config.Password ?? string.Empty, ct)
                .ConfigureAwait(false);
        }

        await client.SendAsync(FormatOptions.Default, new SendRequest(message), ct).ConfigureAwait(false);
        await client.DisconnectAsync(true, ct).ConfigureAwait(false);
    }
}
