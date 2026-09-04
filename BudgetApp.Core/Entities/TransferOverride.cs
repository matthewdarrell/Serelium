using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Per-plan override of a real Transfer. See ExpenseOverride for semantics.
/// </summary>
public class TransferOverride : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public int BudgetPlanId { get; set; }
    public int TransferId { get; set; }

    public bool IsTombstone { get; set; }

    public string? Name { get; set; }
    public string? Description { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? Notes { get; set; }
    public bool? IsAutoPay { get; set; }
    public bool? UseDynamicAmount { get; set; }
    public string? DynamicAmountType { get; set; }
    public bool? IsActive { get; set; }
    public int? CategoryId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }

    public string OverriddenFields { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Transfer? Transfer { get; set; }
}
