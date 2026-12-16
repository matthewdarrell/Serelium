using BudgetApp.Core.Billing;

namespace BudgetApp.Core.Interfaces;

public interface IStripeWebhookHandler
{
    Task<StripeWebhookResult> HandleAsync(string payload, string? signatureHeader, CancellationToken cancellationToken = default);
}
