using BudgetApp.Core.Billing;

namespace BudgetApp.Core.Interfaces;

public interface IEntitlementService
{
    /// <summary>
    /// True when the current actor may change tenant data. Always true when SaaS mode is off,
    /// when the actor is the system admin, or when no workspace is on the context yet
    /// (API-key last-used writes happen before the workspace middleware).
    /// </summary>
    Task<bool> WritesAllowedAsync(CancellationToken cancellationToken = default);

    Task<BillingAccess> CurrentAsync(CancellationToken cancellationToken = default);
}
