using BudgetApp.Core.Common;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A budget tenancy. One workspace = one Real Budget + its what-if plans.
/// Many users can belong to one workspace; a user belongs to exactly one.
/// </summary>
public class Workspace
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? OwnerUserId { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;

    /// <summary>Existing rows stay <c>none</c>. Signup sets <c>trialing</c>. Webhooks and the admin page fill the rest.</summary>
    public string SubscriptionStatus { get; set; } = SubscriptionStatuses.None;

    public DateTime? TrialEndsAt { get; set; }
    public DateTime? GraceUntil { get; set; }
    public DateTime? CurrentPeriodEnd { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public string? StripeCustomerId { get; set; }
    public string? StripeSubscriptionId { get; set; }
    public string? StripePriceId { get; set; }
    public string PlanCode { get; set; } = SubscriptionStatuses.HouseholdPlan;
}
