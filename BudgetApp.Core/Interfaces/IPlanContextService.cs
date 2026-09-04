namespace BudgetApp.Core.Interfaces;

/// <summary>
/// Service to track and manage the active budget plan context for the current user session
/// </summary>
public interface IPlanContextService
{
    /// <summary>
    /// The ID of the currently active plan, or null for the real budget
    /// </summary>
    int? ActivePlanId { get; }

    /// <summary>
    /// The name of the currently active plan, or null for the real budget
    /// </summary>
    string? ActivePlanName { get; }

    /// <summary>
    /// True if viewing a plan, false if viewing real budget
    /// </summary>
    bool IsViewingPlan { get; }

    /// <summary>
    /// Event fired when the active plan changes
    /// </summary>
    event Action? OnPlanChanged;

    /// <summary>
    /// Event fired when the list of plans changes (created, deleted, renamed, applied)
    /// </summary>
    event Action? OnPlansListChanged;

    /// <summary>
    /// Set the active plan context
    /// </summary>
    /// <param name="planId">Plan ID or null for real budget</param>
    /// <param name="planName">Plan name or null for real budget</param>
    void SetActivePlan(int? planId, string? planName);

    /// <summary>
    /// Notify subscribers that the list of plans has changed
    /// </summary>
    void NotifyPlansChanged();
}
