using System.Net;
using System.Net.Mail;
using Wayhunter.Infrastructure.Integrations.Email;

namespace Wayhunter.Api.Services.IdentitySocial;

public interface IGmailSmtpTransport
{
    Task SendAsync(MailMessage message, string username, string appPassword,
        CancellationToken cancellationToken);
}

public sealed class GmailSmtpTransport : IGmailSmtpTransport
{
    public async Task SendAsync(MailMessage message, string username, string appPassword,
        CancellationToken cancellationToken)
    {
        using var client = new SmtpClient("smtp.gmail.com", 587)
        {
            EnableSsl = true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(username, appPassword)
        };
        await client.SendMailAsync(message, cancellationToken);
    }
}

public sealed class GmailSmtpSender(
    IConfiguration configuration,
    IGmailSmtpTransport transport,
    ILogger<GmailSmtpSender> logger)
{
    public async Task<bool> SendAsync(string recipient, OtpEmailContent content,
        CancellationToken cancellationToken)
    {
        var sender = configuration["Identity:Email:SenderAddress"]?.Trim();
        var username = configuration["Identity:Email:GmailSmtp:Username"]?.Trim();
        var appPassword = configuration["Identity:Email:GmailSmtp:AppPassword"];
        if (string.IsNullOrWhiteSpace(sender) ||
            string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(appPassword))
        {
            logger.LogWarning("Registration OTP Gmail SMTP unavailable. Category=MissingConfiguration.");
            return false;
        }

        if (!MailAddress.TryCreate(sender, out var from) ||
            !MailAddress.TryCreate(username, out var authenticatedUser) ||
            !string.Equals(from.Address, authenticatedUser.Address, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Registration OTP Gmail SMTP unavailable. Category=InvalidSenderConfiguration.");
            return false;
        }

        if (!MailAddress.TryCreate(recipient, out var to))
        {
            logger.LogWarning("Registration OTP Gmail SMTP unavailable. Category=InvalidRecipient.");
            return false;
        }

        // App Passwords can be displayed in groups separated by spaces.
        appPassword = string.Concat(appPassword.Where(static character => !char.IsWhiteSpace(character)));
        if (appPassword.Length == 0)
        {
            logger.LogWarning("Registration OTP Gmail SMTP unavailable. Category=MissingConfiguration.");
            return false;
        }

        try
        {
            using var message = new MailMessage(from, to)
            {
                Subject = content.Subject,
                Body = content.TextBody,
                IsBodyHtml = false
            };
            if (!string.IsNullOrWhiteSpace(content.HtmlBody))
                message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
                    content.HtmlBody, null, "text/html"));
            await transport.SendAsync(message, username, appPassword, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SmtpException exception)
        {
            logger.LogWarning("Registration OTP Gmail SMTP failed. Category=SmtpFailure StatusCode={StatusCode}.",
                exception.StatusCode);
            return false;
        }
        catch (Exception)
        {
            logger.LogWarning("Registration OTP Gmail SMTP failed. Category=TransportFailure.");
            return false;
        }
    }
}

public sealed class GmailSmtpIdentityOtpEmailSender(GmailSmtpSender sender) : IIdentityOtpEmailSender
{
    public Task<bool> SendAsync(string recipientEmail, OtpEmailContent content,
        CancellationToken cancellationToken = default) =>
        sender.SendAsync(recipientEmail, content, cancellationToken);
}
