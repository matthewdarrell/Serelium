using BudgetApp.Core.Entities;

namespace BudgetApp.Core.Interfaces;

public interface IBudgetPlanRepository : IRepository<BudgetPlan>
{
    Task<IEnumerable<BudgetPlan>> GetActivePlansAsync();
    Task<BudgetPlan?> GetPlanByNameAsync(string name);
    Task<bool> PlanNameExistsAsync(string name, int? excludeId = null);
}
