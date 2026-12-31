using BudgetApp.Core.Billing;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Billing;

public sealed class EntitlementService : IEntitlementService
{
    private readonly IOptions<SaasOptions> _options;
    private readonly IWorkspaceContext _workspace;
    private readonly IDbContextFactory<BudgetDbContext> _contexts;

    public EntitlementService(
        IOptions<SaasOptions> options,
        IWorkspaceContext workspace,
        IDbContextFactory<BudgetDbContext> contexts)
    {
        _options = options;
        _workspace = workspace;
        _contexts = contexts;
    }

    public async Task<bool> WritesAllowedAsync(CancellationToken cancellationToken = default) =>
        (await CurrentAsync(cancellationToken)).WritesAllowed;

    public async Task<BillingAccess> CurrentAsync(CancellationToken cancellationToken = default)
    {
        var options = _options.Value;
        if (!options.Enabled)
        {
            return new BillingAccess(false, true, SubscriptionStatuses.None, null, null, null, SubscriptionStatuses.HouseholdPlan);
        }

        if (_workspace.IsSystemAdmin || options.FreeBilling)
        {
            return await AccessForWorkspaceAsync(allowedOverride: true, cancellationToken);
        }

        if (_workspace.WorkspaceId is not int)
        {
            return new BillingAccess(true, true, SubscriptionStatuses.None, null, null, null, SubscriptionStatuses.HouseholdPlan);
        }

        return await AccessForWorkspaceAsync(allowedOverride: null, cancellationToken);
    }

    private async Task<BillingAccess> AccessForWorkspaceAsync(bool? allowedOverride, CancellationToken cancellationToken)
    {
        if (_workspace.WorkspaceId is not int id)
        {
            return new BillingAccess(
                true,
                allowedOverride ?? false,
                SubscriptionStatuses.None,
                null,
                null,
                null,
                SubscriptionStatuses.HouseholdPlan);
        }

        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var row = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(workspace => workspace.Id == id, cancellationToken);
        if (row == null)
        {
            return new BillingAccess(true, false, SubscriptionStatuses.None, null, null, null, SubscriptionStatuses.HouseholdPlan);
        }

        var now = DateTime.UtcNow;
        var allowed = allowedOverride ?? EntitlementRules.WritesAllowed(
            row.SubscriptionStatus,
            row.TrialEndsAt,
            row.GraceUntil,
            row.CurrentPeriodEnd,
            now);
        return new BillingAccess(
            true,
            allowed,
            row.SubscriptionStatus,
            row.TrialEndsAt,
            row.GraceUntil,
            row.CurrentPeriodEnd,
            row.PlanCode);
    }
}
