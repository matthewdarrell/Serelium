using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Per-plan override of a real Expense. When a plan is active, fields listed in
/// OverriddenFields replace the corresponding fields on the real Expense (or the
/// whole expense is hidden if IsTombstone is true).
/// </summary>
public class ExpenseOverride : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public int BudgetPlanId { get; set; }
    public int ExpenseId { get; set; }

    /// <summary>True hides the target real Expense entirely in this plan.</summary>
    public bool IsTombstone { get; set; }

    // Overridable fields (mirror of Expense). All nullable; the OverriddenFields
    // CSV determines which ones are actually applied (null in CSV = inherit;
    // listed in CSV = use this column value even if it's null).
    public string? Name { get; set; }
    public string? Description { get; set; }
    public decimal? Amount { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Frequency { get; set; }
    public int? FrequencyInterval { get; set; }
    public string? ExpenseType { get; set; }
    public bool? AutoPay { get; set; }
    public bool? IsActive { get; set; }
    public int? CategoryId { get; set; }
    public int? PaymentAccountId { get; set; }

    /// <summary>
    /// CSV of property names that are intentionally overridden. A field is overridden
    /// iff its name appears here, regardless of column value. This disambiguates
    /// "set to null" from "inherit real value."
    /// </summary>
    public string OverriddenFields { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Expense? Expense { get; set; }
}
