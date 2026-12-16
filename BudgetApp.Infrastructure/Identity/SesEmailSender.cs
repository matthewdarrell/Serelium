using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// Sends through the Amazon SES v2 API. The client is supplied by the caller so tests can pass a
/// fake and production can pass a client that uses the default AWS credential chain (the ECS task role).
/// The message body is never written to the log.
/// </summary>
public class SesEmailSender : ITransactionalEmail
{
    private readonly IAmazonSimpleEmailServiceV2 _client;
    private readonly string _from;
    private readonly string? _configurationSet;
    private readonly ILogger<SesEmailSender> _logger;

    public SesEmailSender(
        IAmazonSimpleEmailServiceV2 client,
        string from,
        string? configurationSet,
        ILogger<SesEmailSender> logger)
    {
        _client = client;
        _from = from;
        _configurationSet = string.IsNullOrWhiteSpace(configurationSet) ? null : configurationSet.Trim();
        _logger = logger;
    }

    public async Task SendAsync(string to, string subject, string textBody, CancellationToken cancellationToken = default)
    {
        var request = new SendEmailRequest
        {
            FromEmailAddress = _from,
            Destination = new Destination { ToAddresses = [to] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Charset = "UTF-8", Data = subject },
                    Body = new Body
                    {
                        Text = new Content { Charset = "UTF-8", Data = textBody }
                    }
                }
            }
        };
        if (_configurationSet != null)
            request.ConfigurationSetName = _configurationSet;

        try
        {
            var response = await _client.SendEmailAsync(request, cancellationToken);
            _logger.LogInformation(
                "Sent transactional email via SES to {Recipient} with subject {Subject}. MessageId {MessageId}.",
                to,
                subject,
                response.MessageId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "SES send failed for {Recipient} with subject {Subject}. {ErrorType}: {ErrorMessage}",
                to,
                subject,
                ex.GetType().Name,
                ex.Message);
            throw;
        }
    }
}
