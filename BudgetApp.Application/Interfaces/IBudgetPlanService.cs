using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IBudgetPlanService
{
    Task<IEnumerable<BudgetPlan>> GetAllPlansAsync();
    Task<BudgetPlan?> GetPlanAsync(int planId);
    Task<BudgetPlan> CreatePlanAsync(string name, string? description = null);
    Task DeletePlanAsync(int planId);
    Task<BudgetPlan> RenamePlanAsync(int planId, string newName);
    Task ApplyPlanAsync(int planId);
    Task<BudgetPlan> ClonePlanAsync(int sourcePlanId, string name, string? description = null);
}
