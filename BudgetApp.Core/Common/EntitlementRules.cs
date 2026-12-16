namespace BudgetApp.Core.Common;

/// <summary>
/// Write access for one workspace. The system admin is handled by the caller.
/// Dates are compared with <c>now &lt; end</c>, so the instant the window ends writes stop.
/// </summary>
public static class EntitlementRules
{
    public static bool WritesAllowed(
        string? status,
        DateTime? trialEndsAt,
        DateTime? graceUntil,
        DateTime? currentPeriodEnd,
        DateTime utcNow)
    {
        switch (status)
        {
            case SubscriptionStatuses.Trialing:
                return trialEndsAt.HasValue && utcNow < trialEndsAt.Value;
            case SubscriptionStatuses.Active:
                return true;
            case SubscriptionStatuses.PastDue:
                return graceUntil.HasValue && utcNow < graceUntil.Value;
            case SubscriptionStatuses.Canceled:
                return currentPeriodEnd.HasValue && utcNow < currentPeriodEnd.Value;
            case SubscriptionStatuses.Incomplete:
                return trialEndsAt.HasValue && utcNow < trialEndsAt.Value;
            default:
                return false;
        }
    }
}
