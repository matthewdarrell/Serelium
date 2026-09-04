using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

/// <summary>
/// Scoped service to track the active budget plan context for the current user session
/// </summary>
public class PlanContextService : IPlanContextService
{
    private int? _activePlanId;
    private string? _activePlanName;

    public int? ActivePlanId => _activePlanId;
    public string? ActivePlanName => _activePlanName;
    public bool IsViewingPlan => _activePlanId.HasValue;

    public event Action? OnPlanChanged;
    public event Action? OnPlansListChanged;

    public void SetActivePlan(int? planId, string? planName)
    {
        _activePlanId = planId;
        _activePlanName = planName;

        // Notify subscribers (including DbContext middleware)
        OnPlanChanged?.Invoke();
    }

    public void NotifyPlansChanged()
    {
        OnPlansListChanged?.Invoke();
    }
}
