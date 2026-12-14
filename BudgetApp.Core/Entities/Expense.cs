using System.Text.Json.Serialization;
using BudgetApp.Core.Common;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

public class Expense : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }

    /// <summary>
    /// Fixed, Estimate, or Unset. Real-budget only: not copied onto ExpenseOverride.
    /// Existing rows default to Unset.
    /// </summary>
    public string AmountPolicy { get; set; } = AmountPolicies.Unset;

    /// <summary>
    /// Bank-descriptor fragments separated by "|". A case-insensitive substring hit
    /// on the transaction name or merchant counts as an alias match.
    /// Real-budget only: not copied onto ExpenseOverride.
    /// </summary>
    public string? MatchAlias { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string Frequency { get; set; } = string.Empty; // Monthly, Weekly, Yearly, etc.
    public int? FrequencyInterval { get; set; } // Multiplier on Frequency unit (e.g. Weekly + 3 = every 3 weeks); null/1 = every unit
    public string ExpenseType { get; set; } = string.Empty; // Fixed, Variable

    // Computed property - always calculated on-the-fly, never stored
    [JsonIgnore]
    public DateTime NextDueDate => CalculateNextDueDate();
    public bool AutoPay { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Foreign keys
    public int CategoryId { get; set; }
    public int? PaymentAccountId { get; set; }
    public int? BudgetPlanId { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Category Category { get; set; } = null!;
    [JsonIgnore]
    public virtual Account? PaymentAccount { get; set; }
    [JsonIgnore]
    public virtual ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();

    // Calculated properties
    public DateTime CalculateNextDueDate()
    {
        var today = DateTime.Today;

        // If we haven't started yet, return start date
        if (today < StartDate)
            return StartDate;

        // If we've ended, return a far future date to indicate no more payments
        if (EndDate.HasValue && today > EndDate.Value)
            return DateTime.MaxValue;

        // For one-time expenses (empty frequency), only execute on start date
        if (string.IsNullOrWhiteSpace(Frequency))
        {
            return today <= StartDate ? StartDate : DateTime.MaxValue;
        }

        // Calculate next due date from StartDate to preserve the original day of month/week
        var nextDue = StartDate;
        while (nextDue <= today)
        {
            nextDue = RecurrenceCalculator.NextOccurrence(nextDue, Frequency, FrequencyInterval);

            // Don't go past end date
            if (EndDate.HasValue && nextDue > EndDate.Value)
                return DateTime.MaxValue;
        }

        return nextDue;
    }
}
