using BudgetApp.Core.Billing;

namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Outbound Stripe calls. Implemented in Infrastructure. Tests substitute a fake so no test opens a socket to Stripe.
/// </summary>
public interface IBillingGateway
{
    Task<BillingSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default);
    Task<BillingSession> CreatePortalAsync(PortalRequest request, CancellationToken cancellationToken = default);
}
