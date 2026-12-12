using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Core.Entities.EmailModels;
using Core.Interfaces;
using Core.Validation;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

public class EmailService(IOptions<EmailSettings> emailSettings) : IEmailService
{
    private readonly EmailSettings _settings = emailSettings.Value;

    public async Task SendEmailAsync(string subject, string body, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient();
        using var message = new MailMessage
        {
            From = new MailAddress(_settings.FromEmail),
            Subject = MailText.Subject(subject),
            SubjectEncoding = Encoding.UTF8,
            // Plain text only: user input never ends up in an HTML part.
            Body = MailText.Body(body),
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };

        // The contact recipient always comes from configuration, never from the request.
        message.To.Add(new MailAddress(_settings.ToEmail));
        await client.SendMailAsync(message, cancellationToken);
    }

    public async Task SendNotificationAsync(
        NotificationEmail email,
        CancellationToken cancellationToken = default)
    {
        // Checked again here (not only in model validation): exactly one mailbox, added as
        // a single address object so it can never be read as a comma-separated list.
        if (!SingleMailbox.TryParse(email.ToEmail, out var recipient))
            throw new ArgumentException("The recipient must be exactly one email address.", nameof(email));

        using var client = CreateClient();
        using var message = new MailMessage
        {
            From = new MailAddress(_settings.FromEmail),
            Subject = MailText.Subject(email.Subject),
            SubjectEncoding = Encoding.UTF8,
            Body = email.Text,
            BodyEncoding = Encoding.UTF8
        };
        message.To.Add(recipient);

        message.AlternateViews.Add(
            AlternateView.CreateAlternateViewFromString(email.Html, Encoding.UTF8, MediaTypeNames.Text.Html));

        // Stable across worker retries. SMTP itself does not guarantee exactly-once delivery.
        message.Headers.Add("Message-ID", $"<{email.DeliveryId}@{message.From!.Host}>");

        if (email.UnsubscribeUrl is not null)
        {
            var url = new Uri(email.UnsubscribeUrl, UriKind.Absolute);
            if (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
                throw new ArgumentException("Unsubscribe links require HTTPS.", nameof(email));

            message.Headers.Add("List-Unsubscribe", $"<{url.AbsoluteUri}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }

        await client.SendMailAsync(message, cancellationToken);
    }

    protected virtual SmtpClient CreateClient() => new(_settings.SmtpServer, _settings.SmtpPort)
    {
        Credentials = new NetworkCredential(_settings.FromEmail, _settings.Password),
        EnableSsl = true
    };
}
