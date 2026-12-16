using BudgetApp.Core.Billing;

namespace BudgetApp.Core.Interfaces;

public interface IBillingService
{
    Task<BillingPage> GetForActorAsync(string actorUserId, CancellationToken cancellationToken = default);
    Task<BillingSession> StartCheckoutAsync(string actorUserId, string successUrl, string cancelUrl, CancellationToken cancellationToken = default);
    Task<BillingSession> StartPortalAsync(string actorUserId, string returnUrl, CancellationToken cancellationToken = default);
}
