using System.Net;
using System.Net.Mail;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Infrastructure.Identity;

/// <summary>
/// SMTP delivery for Mailpit (local) and SES SMTP (hosted, once credentials are configured).
/// The SES API adapter can replace this later without changing callers.
/// </summary>
public class SmtpEmailSender : ITransactionalEmail
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _from;
    private readonly string _username;
    private readonly string _password;
    private readonly bool _useSsl;
    private readonly int _timeoutMilliseconds;

    public SmtpEmailSender(
        string host,
        int port,
        string from,
        string username,
        string password,
        bool useSsl,
        int timeoutMilliseconds = 100_000)
    {
        _host = host;
        _port = port;
        _from = from;
        _username = username;
        _password = password;
        _useSsl = useSsl;
        _timeoutMilliseconds = timeoutMilliseconds;
    }

    public async Task SendAsync(string to, string subject, string textBody, CancellationToken cancellationToken = default)
    {
#pragma warning disable SYSLIB0014 // SmtpClient is the Mailpit and SES SMTP path. An API sender can replace it later.
        using var client = new SmtpClient(_host, _port)
        {
            EnableSsl = _useSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = _timeoutMilliseconds
        };
#pragma warning restore SYSLIB0014
        if (!string.IsNullOrEmpty(_username))
            client.Credentials = new NetworkCredential(_username, _password);

        using var message = new MailMessage(_from, to, subject, textBody);
        await client.SendMailAsync(message, cancellationToken);
    }
}
