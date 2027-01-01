using System.Net;
using System.Net.Sockets;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using BudgetApp.Core.Configuration;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace BudgetApp.Tests.Unit;

public class SaasEmailSenderTests
{
    [Fact]
    public async Task SuppressedSender_DoesNotLogTheBody()
    {
        var logger = new CaptureLogger<LoggingEmailSender>();
        var sender = new LoggingEmailSender(logger, suppressed: true);

        await sender.SendAsync("person@example.com", "Subject line", "SECRET-BODY-VALUE");

        var text = string.Join("\n", logger.Lines);
        Assert.Contains("suppressed", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET-BODY-VALUE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("person@example.com", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoggingSender_RecordsRecipientAndSubject_WithoutTheBody()
    {
        var logger = new CaptureLogger<LoggingEmailSender>();
        var sender = new LoggingEmailSender(logger, suppressed: false);

        await sender.SendAsync("person@example.com", "Subject line", "VISIBLE-BODY");

        var text = string.Join("\n", logger.Lines);
        Assert.Contains("person@example.com", text, StringComparison.Ordinal);
        Assert.Contains("Subject line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("VISIBLE-BODY", text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 10000)]
    public async Task SmtpSender_ConnectsToTheConfiguredPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var accept = AcceptAndCloseAsync(listener, cts.Token);
        try
        {
            var sender = new SmtpEmailSender(
                "127.0.0.1",
                port,
                "noreply@example.com",
                "",
                "",
                useSsl: false,
                timeoutMilliseconds: 1000);

            await Assert.ThrowsAnyAsync<Exception>(() =>
                sender.SendAsync("person@example.com", "Hello", "body text", cts.Token));
        }
        finally
        {
            listener.Stop();
            try { await accept; } catch (OperationCanceledException) { }
        }
    }

    private static async Task AcceptAndCloseAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var tcp = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = tcp.GetStream();
        var banner = System.Text.Encoding.ASCII.GetBytes("220 localhost\r\n");
        await stream.WriteAsync(banner, cancellationToken);
    }

    [Theory]
    [InlineData(false, "", typeof(LoggingEmailSender))]
    [InlineData(true, "", typeof(LoggingEmailSender))]
    [InlineData(true, "127.0.0.1", typeof(SmtpEmailSender))]
    public void Registration_FollowsTheFlagAndHost(bool enabled, string host, Type senderType)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructureInMemory("SaasMail_" + Guid.NewGuid().ToString("N"));
        services.Configure<SaasOptions>(options =>
        {
            options.Enabled = enabled;
            options.Smtp.Host = host;
        });

        using var provider = services.BuildServiceProvider();
        var sender = provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>();
        Assert.IsType(senderType, sender);
    }

    [Fact]
    public async Task SesSender_SendsTheMessageAndDoesNotLogTheBody()
    {
        const string body = "https://app.example/verify-email?token=SECRET-TOKEN-VALUE";
        var ses = new Mock<IAmazonSimpleEmailServiceV2>();
        SendEmailRequest? captured = null;
        CancellationToken seen = default;
        ses.Setup(client => client.SendEmailAsync(It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SendEmailRequest, CancellationToken>((request, token) =>
            {
                captured = request;
                seen = token;
            })
            .ReturnsAsync(new SendEmailResponse { MessageId = "ses-msg-1" });

        var logger = new CaptureLogger<SesEmailSender>();
        var sender = new SesEmailSender(ses.Object, "noreply@example.com", configurationSet: "  ", logger);
        using var cts = new CancellationTokenSource();
        await sender.SendAsync("person@example.com", "Verify your email", body, cts.Token);

        Assert.NotNull(captured);
        Assert.Equal("noreply@example.com", captured!.FromEmailAddress);
        Assert.Equal("person@example.com", Assert.Single(captured.Destination.ToAddresses));
        Assert.Equal("Verify your email", captured.Content.Simple.Subject.Data);
        Assert.Equal("UTF-8", captured.Content.Simple.Subject.Charset);
        Assert.Equal(body, captured.Content.Simple.Body.Text.Data);
        Assert.Equal("UTF-8", captured.Content.Simple.Body.Text.Charset);
        Assert.True(string.IsNullOrEmpty(captured.ConfigurationSetName));
        Assert.Equal(cts.Token, seen);
        var text = string.Join("\n", logger.Lines);
        Assert.Contains("person@example.com", text, StringComparison.Ordinal);
        Assert.Contains("Verify your email", text, StringComparison.Ordinal);
        Assert.Contains("ses-msg-1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TOKEN-VALUE", text, StringComparison.Ordinal);
        Assert.DoesNotContain(body, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SesSender_SetsTheConfigurationSetWhenConfigured()
    {
        var ses = new Mock<IAmazonSimpleEmailServiceV2>();
        SendEmailRequest? captured = null;
        ses.Setup(client => client.SendEmailAsync(It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SendEmailRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new SendEmailResponse { MessageId = "ses-msg-2" });

        var sender = new SesEmailSender(
            ses.Object,
            "noreply@example.com",
            "  budget-mail  ",
            new CaptureLogger<SesEmailSender>());
        await sender.SendAsync("person@example.com", "Hello", "body");

        Assert.Equal("budget-mail", captured!.ConfigurationSetName);
    }

    [Fact]
    public async Task SesSender_FailureLogOmitsTheBody()
    {
        var ses = new Mock<IAmazonSimpleEmailServiceV2>();
        ses.Setup(client => client.SendEmailAsync(It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("ses rejected"));
        var logger = new CaptureLogger<SesEmailSender>();
        var sender = new SesEmailSender(ses.Object, "noreply@example.com", null, logger);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync("person@example.com", "Verify your email", "SECRET-TOKEN-VALUE"));

        Assert.Equal("ses rejected", error.Message);
        var text = string.Join("\n", logger.Lines);
        Assert.Contains("ses rejected", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TOKEN-VALUE", text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 5000)]
    public async Task Registration_SelectsSesFromTheInjectedClient()
    {
        var ses = new Mock<IAmazonSimpleEmailServiceV2>();
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "ses";
            options.Email.From = "noreply@example.com";
            options.Email.SesRegion = "us-east-1";
            options.Smtp.Host = "mailpit";
        }, ses.Object);

        var sender = provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>();
        Assert.IsType<SesEmailSender>(sender);
        ses.Verify(
            client => client.SendEmailAsync(It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        await Task.CompletedTask;
    }

    [Fact(Timeout = 5000)]
    public async Task Registration_SesWithoutRegionThrowsBeforeCreatingAClient()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "Ses";
            options.Email.From = "noreply@example.com";
        });

        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>());
        Assert.Contains("Saas:Email:SesRegion", error.Message, StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    [Fact(Timeout = 5000)]
    public async Task Registration_SesWithoutFromThrowsBeforeCreatingAClient()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "Ses";
            options.Email.SesRegion = "us-east-1";
        });

        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>());
        Assert.Contains("Saas:Email:From", error.Message, StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    [Fact(Timeout = 5000)]
    public async Task Registration_DisabledIgnoresSes()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = false;
            options.Email.Provider = "Ses";
            options.Email.From = "noreply@example.com";
            options.Email.SesRegion = "us-east-1";
        });

        var sender = provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>();
        Assert.IsType<LoggingEmailSender>(sender);
        await Task.CompletedTask;
    }

    [Fact]
    public void Registration_ExplicitLogIgnoresTheSmtpHost()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "Log";
            options.Smtp.Host = "127.0.0.1";
        });

        var sender = provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>();
        Assert.IsType<LoggingEmailSender>(sender);
    }

    [Fact]
    public void Registration_UnknownProviderThrows()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "Sendgrid";
        });

        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>());
        Assert.Contains("Saas:Email:Provider", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registration_ExplicitSmtpWithoutHostThrows()
    {
        using var provider = BuildMailProvider(options =>
        {
            options.Enabled = true;
            options.Email.Provider = "Smtp";
        });

        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<BudgetApp.Core.Interfaces.ITransactionalEmail>());
        Assert.Contains("Saas:Smtp:Host", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider BuildMailProvider(Action<SaasOptions> configure, IAmazonSimpleEmailServiceV2? ses = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructureInMemory("SaasMail_" + Guid.NewGuid().ToString("N"));
        services.Configure(configure);
        if (ses != null)
            services.AddSingleton(ses);
        return services.BuildServiceProvider();
    }

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception));
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose() { }
    }
}
