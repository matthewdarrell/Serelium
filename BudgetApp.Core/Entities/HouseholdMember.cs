using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// A person who eats meals from the household meal plan. Members exist so a planned meal can
/// record who is actually eating, letting recipe quantities scale by real headcount instead of
/// a fixed guess.
///
/// Not plan-scoped: meal planning models real-world state, not budget what-ifs, so there is no
/// BudgetPlanId and no global query filter (see BudgetDbContext.OnModelCreating).
/// </summary>
public class HouseholdMember : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// How many servings this person typically eats. Snapshotted onto each meal attendance
    /// record at add time, so editing a member later never rewrites past meals.
    /// Zero is valid (a guest who is present but doesn't eat).
    /// </summary>
    public decimal DefaultServings { get; set; } = 1.0m;

    public string Notes { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }
}
