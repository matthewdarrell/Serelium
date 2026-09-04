using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Per-plan override of a real Income. See ExpenseOverride for semantics.
/// </summary>
public class IncomeOverride : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public int BudgetPlanId { get; set; }
    public int IncomeId { get; set; }

    public bool IsTombstone { get; set; }

    public string? Name { get; set; }
    public string? Description { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public bool? IsAutoPay { get; set; }
    public bool? IsActive { get; set; }
    public int? CategoryId { get; set; }
    public int? DepositAccountId { get; set; }

    public string OverriddenFields { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Income? Income { get; set; }
}
