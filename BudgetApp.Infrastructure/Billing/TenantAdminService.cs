using BudgetApp.Core.Billing;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Infrastructure.Billing;

public sealed class TenantAdminService : ITenantAdminService
{
    private readonly IDbContextFactory<BudgetDbContext> _contexts;
    private readonly UserManager<ApplicationUser> _users;

    public TenantAdminService(IDbContextFactory<BudgetDbContext> contexts, UserManager<ApplicationUser> users)
    {
        _contexts = contexts;
        _users = users;
    }

    public async Task<IReadOnlyList<TenantAdminRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().OrderBy(item => item.Id).ToListAsync(cancellationToken);
        var ownerIds = workspaces
            .Select(item => item.OwnerUserId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct()
            .ToList();
        var owners = await _users.Users.AsNoTracking()
            .Where(user => ownerIds.Contains(user.Id))
            .ToListAsync(cancellationToken);
        var byId = owners.ToDictionary(user => user.Id);
        var now = DateTime.UtcNow;

        return workspaces.Select(workspace =>
        {
            byId.TryGetValue(workspace.OwnerUserId ?? "", out var owner);
            return new TenantAdminRow
            {
                WorkspaceId = workspace.Id,
                WorkspaceName = workspace.Name,
                OwnerEmail = owner?.Email,
                OwnerUserName = owner?.UserName,
                Status = workspace.SubscriptionStatus,
                PlanCode = workspace.PlanCode,
                TrialEndsAt = workspace.TrialEndsAt,
                GraceUntil = workspace.GraceUntil,
                CurrentPeriodEnd = workspace.CurrentPeriodEnd,
                StripeCustomerId = workspace.StripeCustomerId,
                StripeSubscriptionId = workspace.StripeSubscriptionId,
                WritesAllowed = EntitlementRules.WritesAllowed(
                    workspace.SubscriptionStatus,
                    workspace.TrialEndsAt,
                    workspace.GraceUntil,
                    workspace.CurrentPeriodEnd,
                    now)
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<AuditEvent>> RecentAuditAsync(int take, CancellationToken cancellationToken = default)
    {
        if (take < 1)
            take = 1;
        if (take > 100)
            take = 100;

        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        return await db.AuditEvents.AsNoTracking()
            .OrderByDescending(item => item.OccurredUtc)
            .ThenByDescending(item => item.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task ExtendTrialAsync(int workspaceId, int days, string? note, string actorUserId, CancellationToken cancellationToken = default)
    {
        if (days < 1 || days > 366)
            throw new ArgumentOutOfRangeException(nameof(days), "Trial extension must be between 1 and 366 days.");

        await RequireAdminAsync(actorUserId);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var workspace = await db.Workspaces.FirstOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace == null)
            throw new InvalidOperationException("Workspace was not found.");

        var start = workspace.TrialEndsAt is DateTime existing && existing > DateTime.UtcNow
            ? existing
            : DateTime.UtcNow;
        workspace.TrialEndsAt = start.AddDays(days);
        if (string.IsNullOrWhiteSpace(workspace.StripeSubscriptionId)
            && workspace.SubscriptionStatus is not (SubscriptionStatuses.Active or SubscriptionStatuses.PastDue))
        {
            workspace.SubscriptionStatus = SubscriptionStatuses.Trialing;
        }

        AddAudit(db, workspace.Id, actorUserId, "Extended trial by " + days + " days.", note);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkCompedAsync(int workspaceId, string? note, string actorUserId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(actorUserId);
        await using var db = await _contexts.CreateDbContextAsync(cancellationToken);
        var workspace = await db.Workspaces.FirstOrDefaultAsync(item => item.Id == workspaceId, cancellationToken);
        if (workspace == null)
            throw new InvalidOperationException("Workspace was not found.");

        workspace.SubscriptionStatus = SubscriptionStatuses.Active;
        workspace.GraceUntil = null;
        AddAudit(db, workspace.Id, actorUserId, "Marked workspace comped.", note);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RequireAdminAsync(string actorUserId)
    {
        var actor = await _users.FindByIdAsync(actorUserId);
        if (actor == null || !actor.IsSystemAdmin)
            throw new UnauthorizedAccessException("Only the system admin can manage tenants.");
    }

    private static void AddAudit(BudgetDbContext db, int workspaceId, string actorUserId, string action, string? note)
    {
        var clean = (note ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
        if (clean.Length > 200)
            clean = clean[..200];
        var summary = string.IsNullOrEmpty(clean) ? action : action + " " + clean;
        if (summary.Length > 500)
            summary = summary[..500];

        db.AuditEvents.Add(new AuditEvent
        {
            OccurredUtc = DateTime.UtcNow,
            EventType = AuditEventTypes.AdminAction,
            WorkspaceId = workspaceId,
            ActorUserId = actorUserId,
            Summary = summary
        });
    }
}
