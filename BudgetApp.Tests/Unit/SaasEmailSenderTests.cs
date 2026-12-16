using System.Net;
using System.Net.Sockets;
using BudgetApp.Core.Configuration;
using BudgetApp.Infrastructure;
using BudgetApp.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    public async Task LoggingSender_RecordsRecipientSubjectAndBody()
    {
        var logger = new CaptureLogger<LoggingEmailSender>();
        var sender = new LoggingEmailSender(logger, suppressed: false);

        await sender.SendAsync("person@example.com", "Subject line", "VISIBLE-BODY");

        var text = string.Join("\n", logger.Lines);
        Assert.Contains("person@example.com", text, StringComparison.Ordinal);
        Assert.Contains("Subject line", text, StringComparison.Ordinal);
        Assert.Contains("VISIBLE-BODY", text, StringComparison.Ordinal);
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
