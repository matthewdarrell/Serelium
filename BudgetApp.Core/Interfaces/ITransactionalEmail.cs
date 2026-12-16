namespace BudgetApp.Core.Interfaces;

public interface ITransactionalEmail
{
    Task SendAsync(string to, string subject, string textBody, CancellationToken cancellationToken = default);
}
