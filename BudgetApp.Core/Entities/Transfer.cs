using System.Text.Json.Serialization;

namespace BudgetApp.Core.Entities;

public class Transfer
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string Frequency { get; set; } = string.Empty; // Monthly, Weekly, Yearly, Biweekly, etc.
    public string Notes { get; set; } = string.Empty;

    // Computed property - always calculated on-the-fly, never stored
    [JsonIgnore]
    public DateTime NextDueDate => CalculateNextDueDate();
    public bool IsAutoPay { get; set; }
    public bool UseDynamicAmount { get; set; } // Calculate transfer amount dynamically based on account balance
    public string? DynamicAmountType { get; set; } // "StatementBalance" or "CurrentBalance"
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Foreign keys
    public int CategoryId { get; set; }
    public int? FromAccountId { get; set; }
    public int? ToAccountId { get; set; }
    public int? BudgetPlanId { get; set; }

    // Navigation properties
    [JsonIgnore]
    public virtual BudgetPlan? BudgetPlan { get; set; }
    [JsonIgnore]
    public virtual Category Category { get; set; } = null!;
    [JsonIgnore]
    public virtual Account? FromAccount { get; set; }
    [JsonIgnore]
    public virtual Account? ToAccount { get; set; }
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

        // For one-time transfers (empty frequency), only execute on start date
        if (string.IsNullOrWhiteSpace(Frequency))
        {
            return today <= StartDate ? StartDate : DateTime.MaxValue;
        }

        // Calculate next due date from StartDate to preserve the original day of month/week
        var nextDue = StartDate;
        while (nextDue <= today)
        {
            nextDue = Frequency.ToLower() switch
            {
                "monthly" => nextDue.AddMonths(1),
                "weekly" => nextDue.AddDays(7),
                "biweekly" => nextDue.AddDays(14),
                "yearly" => nextDue.AddYears(1),
                "quarterly" => nextDue.AddMonths(3),
                _ => DateTime.MaxValue // Unknown frequency, treat as one-time
            };

            // Don't go past end date
            if (EndDate.HasValue && nextDue > EndDate.Value)
                return DateTime.MaxValue;
        }

        return nextDue;
    }
}
