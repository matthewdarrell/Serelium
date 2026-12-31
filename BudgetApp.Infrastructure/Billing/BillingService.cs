using BudgetApp.Core.Billing;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Infrastructure.Billing;

public sealed class BillingService : IBillingService
{
    private readonly IOptions<SaasOptions> _options;
    private readonly IBillingGateway _gateway;
    private readonly IDbContextFactory<BudgetDbContext> _contexts;
    private readonly UserManager<ApplicationUser> _users;

    public BillingService(
        IOptions<SaasOptions> options,
        IBillingGateway gateway,
        IDbContextFactory<BudgetDbContext> contexts,
        UserManager<ApplicationUser> users)
    {
        _options = options;
        _gateway = gateway;
        _contexts = contexts;
        _users = users;
    }

    public async Task<BillingPage> GetForActorAsync(string actorUserId, CancellationToken cancellationToken = default)
    {
        var (user, workspace) = await LoadActorWorkspaceAsync(actorUserId, cancellationToken);
        if (workspace.OwnerUserId != user.Id && !user.IsSystemAdmin)
            throw new UnauthorizedAccessException("Only the workspace owner can view billing.");

        return PageFor(user, workspace);
    }

    public async Task<BillingSession> StartCheckoutAsync(
        string actorUserId,
        string successUrl,
        string cancelUrl,
        CancellationToken cancellationToken = default)
    {
        var (user, workspace) = await RequireOwnerAsync(actorUserId, cancellationToken);
        if (_options.Value.FreeBilling)
            throw new InvalidOperationException("This workspace has complimentary access. Checkout is not used.");
        var priceId = _options.Value.Stripe?.PriceId?.Trim() ?? "";
        if (priceId.Length == 0)
            throw new InvalidOperationException("Stripe price id is not configured.");

        var request = new CheckoutRequest
        {
            WorkspaceId = workspace.Id,
            OwnerEmail = user.Email ?? "",
            ExistingCustomerId = workspace.StripeCustomerId,
            PriceId = priceId,
            TrialEndsAt = workspace.TrialEndsAt,
            SuccessUrl = successUrl,
            CancelUrl = cancelUrl
        };
        return await _gateway.CreateCheckoutAsync(request, cancellationToken);
    }

    public async Task<BillingSession> StartPortalAsync(
        string actorUserId,
        string returnUrl,
        CancellationToken cancellationToken = default)
    {
        var (_, workspace) = await RequireOwnerAsync(actorUserId, cancellationToken);
        if (string.IsNullOrWhiteSpace(workspace.StripeCustomerId))
            throw new InvalidOperationException("This workspace has no Stripe customer yet.");

        return await _gateway.CreatePortalAsync(
            new PortalRequest { CustomerId = workspace.StripeCustomerId, ReturnUrl = returnUrl },
            cancellationToken);
    }

    private async Task<(ApplicationUser User, Workspace Workspace)> RequireOwnerAsync(string actorUserId, CancellationToken cancellationToken)
    {
        var (user, workspace) = await LoadActorWorkspaceAsync(actorUserId, cancellationToken);
        if (workspace.OwnerUserId != user.Id)
            throw new UnauthorizedAccessException("Only the workspace owner can manage billing.");
        return (user, workspace);
    }

    private async Task<(ApplicationUser User, Workspace Workspace)> LoadActorWorkspaceAsync(string actorUserId, CancellationToken cancellationToken)
    {
        var user = await _users.FindByIdAsync(actorUserId);
        if (user == null)
            throw new InvalidOperationException("User was not found.");

        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(item => item.Id == user.WorkspaceId, cancellationToken);
        if (workspace == null)
            throw new InvalidOperationException("Workspace was not found.");
        return (user, workspace);
    }

    private BillingPage PageFor(ApplicationUser user, Workspace workspace)
    {
        var now = DateTime.UtcNow;
        var writes = user.IsSystemAdmin
            || _options.Value.FreeBilling
            || EntitlementRules.WritesAllowed(
                workspace.SubscriptionStatus,
                workspace.TrialEndsAt,
                workspace.GraceUntil,
                workspace.CurrentPeriodEnd,
                now);
        return new BillingPage
        {
            WorkspaceId = workspace.Id,
            WorkspaceName = workspace.Name,
            Status = workspace.SubscriptionStatus,
            PlanCode = workspace.PlanCode,
            TrialEndsAt = workspace.TrialEndsAt,
            GraceUntil = workspace.GraceUntil,
            CurrentPeriodEnd = workspace.CurrentPeriodEnd,
            CancelAtPeriodEnd = workspace.CancelAtPeriodEnd,
            WritesAllowed = writes,
            StripeCustomerId = workspace.StripeCustomerId,
            StripeSubscriptionId = workspace.StripeSubscriptionId,
            CanManageBilling = workspace.OwnerUserId == user.Id
        };
    }
}
