using Amazon.SimpleEmailV2;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// Picks the mail sender. SaaS mode off always suppresses. An empty provider uses SMTP when a host
/// is configured and otherwise logs. <c>Ses</c> uses the API client already registered in DI when
/// one is present, so tests never build a client and never touch the AWS credential chain.
/// </summary>
public static class TransactionalEmailFactory
{
    public static ITransactionalEmail Create(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<SaasOptions>>().Value;
        var email = options.Email ?? new SaasEmailOptions();
        var smtp = options.Smtp ?? new SaasSmtpOptions();
        if (!options.Enabled)
        {
            return new LoggingEmailSender(
                services.GetRequiredService<ILogger<LoggingEmailSender>>(),
                suppressed: true);
        }

        switch (Resolve(email.Provider, smtp.Host))
        {
            case EmailProvider.Log:
                return new LoggingEmailSender(
                    services.GetRequiredService<ILogger<LoggingEmailSender>>(),
                    suppressed: false);
            case EmailProvider.Smtp:
                if (string.IsNullOrWhiteSpace(smtp.Host))
                {
                    throw new InvalidOperationException(
                        "Saas:Smtp:Host is required when Saas:Email:Provider is Smtp.");
                }

                return new SmtpEmailSender(
                    smtp.Host,
                    smtp.Port,
                    FirstAddress(email.From, smtp.From),
                    smtp.Username ?? "",
                    smtp.Password ?? "",
                    smtp.UseSsl);
            case EmailProvider.Ses:
                var from = email.From?.Trim() ?? "";
                if (from.Length == 0)
                {
                    throw new InvalidOperationException(
                        "Saas:Email:From is required when Saas:Email:Provider is Ses.");
                }

                var region = email.SesRegion?.Trim() ?? "";
                if (region.Length == 0)
                {
                    throw new InvalidOperationException(
                        "Saas:Email:SesRegion is required when Saas:Email:Provider is Ses.");
                }

                var client = services.GetService<IAmazonSimpleEmailServiceV2>()
                    ?? SesEmailClientFactory.Create(region);
                return new SesEmailSender(
                    client,
                    from,
                    email.ConfigurationSet,
                    services.GetRequiredService<ILogger<SesEmailSender>>());
            default:
                throw new InvalidOperationException("Saas:Email:Provider must be Smtp, Ses, or Log.");
        }
    }

    public static EmailProvider Resolve(string? provider, string? smtpHost)
    {
        var name = provider?.Trim() ?? "";
        if (name.Length == 0)
            return string.IsNullOrWhiteSpace(smtpHost) ? EmailProvider.Log : EmailProvider.Smtp;
        if (name.Equals("Smtp", StringComparison.OrdinalIgnoreCase))
            return EmailProvider.Smtp;
        if (name.Equals("Ses", StringComparison.OrdinalIgnoreCase))
            return EmailProvider.Ses;
        if (name.Equals("Log", StringComparison.OrdinalIgnoreCase))
            return EmailProvider.Log;
        throw new InvalidOperationException("Saas:Email:Provider must be Smtp, Ses, or Log.");
    }

    private static string FirstAddress(string? emailFrom, string? smtpFrom)
    {
        if (!string.IsNullOrWhiteSpace(emailFrom))
            return emailFrom.Trim();
        if (!string.IsNullOrWhiteSpace(smtpFrom))
            return smtpFrom.Trim();
        return "noreply@example.com";
    }
}

public enum EmailProvider
{
    Log,
    Smtp,
    Ses
}
