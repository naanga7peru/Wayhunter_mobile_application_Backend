using System.Net;
using System.Net.Http.Json;
using Wayhunter.Infrastructure.Integrations.Email;

namespace Wayhunter.Api.Services.IdentitySocial;

public sealed class BrevoEmailSender(
    HttpClient client,
    IConfiguration configuration,
    ILogger<BrevoEmailSender> logger)
    : IIdentityOtpEmailSender, IPasswordResetEmailSender
{
    public async Task<bool> SendAsync(
        string recipientEmail,
        OtpEmailContent content,
        CancellationToken cancellationToken = default)
    {
        var key = configuration["Identity:Email:BrevoApiKey"];
        var sender = configuration["Identity:Email:SenderAddress"];

        if (string.IsNullOrWhiteSpace(key) ||
            string.IsNullOrWhiteSpace(sender))
        {
            logger.LogWarning("BREVO_EMAIL MissingConfiguration");
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://api.brevo.com/v3/smtp/email");

            request.Headers.Add("api-key", key.Trim());

            request.Content = JsonContent.Create(new
            {
                sender = new
                {
                    name = "WAYHUNTER",
                    email = sender.Trim()
                },
                to = new[]
                {
                    new { email = recipientEmail }
                },
                subject = content.Subject,
                textContent = content.TextBody,
                htmlContent = string.IsNullOrWhiteSpace(content.HtmlBody)
                    ? WebUtility.HtmlEncode(content.TextBody)
                    : content.HtmlBody
            });

            using var response = await client.SendAsync(
                request, cancellationToken);

            logger.LogInformation(
                "BREVO_EMAIL Status={StatusCode}",
                (int)response.StatusCode);

            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            logger.LogWarning("BREVO_EMAIL TransportFailure");
            return false;
        }
    }

    public Task<bool> SendAsync(
        string email,
        string displayName,
        string resetToken,
        int expiryMinutes,
        CancellationToken cancellationToken = default)
    {
        var safeName = WebUtility.HtmlEncode(displayName);
        var safeToken = WebUtility.HtmlEncode(resetToken);

        var content = new OtpEmailContent(
            "Wayhunter password reset",
            $"Hello {displayName},\n\nYour password reset credential is: {resetToken}\n\nIt expires in {expiryMinutes} minutes.",
            $"<html><body><p>Hello {safeName},</p><p>Your password reset credential is:</p><p><code>{safeToken}</code></p><p>It expires in {expiryMinutes} minutes.</p></body></html>");

        return SendAsync(email, content, cancellationToken);
    }
}
