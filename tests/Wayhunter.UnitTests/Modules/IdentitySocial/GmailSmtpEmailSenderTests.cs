using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Wayhunter.Api.Services.IdentitySocial;
using Wayhunter.Infrastructure.Integrations.Email;
using Xunit;

namespace Wayhunter.UnitTests.Modules.IdentitySocial;

public sealed class GmailSmtpEmailSenderTests
{
    private static readonly OtpEmailContent Content = OtpEmailTemplate.Create("Test", "123456", 5);

    [Fact]
    public async Task UsesFakeSmtpTransportWithNormalizedAppPassword()
    {
        var transport = new FakeTransport();
        var logger = new CapturingLogger();
        var sender = new GmailSmtpSender(Config("sender@example.test", "sender@example.test", "abcd efgh"),
            transport, logger);

        Assert.True(await sender.SendAsync("recipient@example.test", Content, CancellationToken.None));
        Assert.Equal(1, transport.Calls);
        Assert.Equal("sender@example.test", transport.Username);
        Assert.Equal("abcdefgh", transport.AppPassword);
        Assert.Equal("recipient@example.test", transport.Recipient);
        Assert.Contains("123456", transport.Body);
        Assert.Equal(1, transport.HtmlAlternates);
        Assert.Empty(logger.Warnings);
    }

    [Theory]
    [InlineData(null, "sender@example.test", "app-password", "MissingConfiguration")]
    [InlineData("sender@example.test", null, "app-password", "MissingConfiguration")]
    [InlineData("sender@example.test", "other@example.test", "app-password", "InvalidSenderConfiguration")]
    public async Task InvalidConfigurationFailsWithoutSendingOrLoggingValues(
        string? address, string? username, string password, string category)
    {
        var transport = new FakeTransport();
        var logger = new CapturingLogger();
        var sender = new GmailSmtpSender(Config(address, username, password), transport, logger);

        Assert.False(await sender.SendAsync("recipient@example.test", Content, CancellationToken.None));
        Assert.Equal(0, transport.Calls);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains(category, warning);
        Assert.DoesNotContain("example.test", warning);
        Assert.DoesNotContain(password, warning);
        Assert.DoesNotContain("123456", warning);
    }

    [Fact]
    public async Task SmtpFailureReturnsFalseAndLogsOnlySafeCategory()
    {
        var transport = new FakeTransport { Fail = true };
        var logger = new CapturingLogger();
        var sender = new GmailSmtpSender(Config("sender@example.test", "sender@example.test", "app-password"),
            transport, logger);

        Assert.False(await sender.SendAsync("recipient@example.test", Content, CancellationToken.None));
        Assert.Equal(1, transport.Calls);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("SmtpFailure", warning);
        Assert.DoesNotContain("secret provider message", warning);
        Assert.DoesNotContain("app-password", warning);
        Assert.DoesNotContain("example.test", warning);
        Assert.DoesNotContain("123456", warning);
    }

    private static IConfiguration Config(string? address, string? username, string? password) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:Email:SenderAddress"] = address,
            ["Identity:Email:GmailSmtp:Username"] = username,
            ["Identity:Email:GmailSmtp:AppPassword"] = password
        }).Build();

    private sealed class FakeTransport : IGmailSmtpTransport
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public string? Username { get; private set; }
        public string? AppPassword { get; private set; }
        public string? Recipient { get; private set; }
        public string? Body { get; private set; }
        public int HtmlAlternates { get; private set; }

        public Task SendAsync(MailMessage message, string username, string appPassword,
            CancellationToken cancellationToken)
        {
            Calls++;
            Username = username;
            AppPassword = appPassword;
            Recipient = message.To.Single().Address;
            Body = message.Body;
            HtmlAlternates = message.AlternateViews.Count;
            if (Fail) throw new SmtpException(SmtpStatusCode.GeneralFailure, "secret provider message");
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger : ILogger<GmailSmtpSender>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level == LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Warnings.Add(formatter(state, exception));
        }
    }
}
