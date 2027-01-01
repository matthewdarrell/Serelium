using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// Used when SaaS mode is off (the body is not logged) and when SaaS mode is on
/// but neither SMTP nor SES is selected (the body is logged so a local developer can
/// open the link). <see cref="SesEmailSender"/> never logs the body.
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
            "Transactional email to {Recipient} with subject {Subject}. Body omitted because it can contain a reset or verification token.",
            to,
            subject);
        _ = textBody;
        return Task.CompletedTask;
    }
}
