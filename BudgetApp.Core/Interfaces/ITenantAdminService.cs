using BudgetApp.Core.Billing;
using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Cross-workspace reads for the system admin. Not a query-filter bypass on a tenant repository.
/// There is no <c>/api/v1</c> route for this.
/// </summary>
public interface ITenantAdminService
{
    Task<IReadOnlyList<TenantAdminRow>> ListAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuditEvent>> RecentAuditAsync(int take, CancellationToken cancellationToken = default);
    Task ExtendTrialAsync(int workspaceId, int days, string? note, string actorUserId, CancellationToken cancellationToken = default);
    Task MarkCompedAsync(int workspaceId, string? note, string actorUserId, CancellationToken cancellationToken = default);
}
