using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// Used when SaaS mode is off (the body is not logged) and when SaaS mode is on
/// but no SMTP host is configured (the body is logged so a local developer can
/// open the link). Hosted environments set an SMTP host and use <see cref="SmtpEmailSender"/>.
/// </summary>
public class LoggingEmailSender : ITransactionalEmail
{
    private readonly ILogger<LoggingEmailSender> _logger;
    private readonly bool _suppressed;

    public LoggingEmailSender(ILogger<LoggingEmailSender> logger, bool suppressed)
    {
        _logger = logger;
        _suppressed = suppressed;
    }

    public Task SendAsync(string to, string subject, string textBody, CancellationToken cancellationToken = default)
    {
        if (_suppressed)
        {
            _logger.LogInformation("Transactional email suppressed because SaaS mode is off.");
            return Task.CompletedTask;
        }

        _logger.LogInformation(
            "Transactional email to {Recipient} with subject {Subject}. Body: {Body}",
            to,
            subject,
            textBody);
        return Task.CompletedTask;
    }
}
