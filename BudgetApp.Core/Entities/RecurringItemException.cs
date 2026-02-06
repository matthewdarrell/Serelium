namespace BudgetApp.Core.Entities;

/// <summary>
/// Tracks exceptions/skips for individual occurrences of recurring items
/// Used to mark specific dates when a recurring expense/income/transfer should not appear in projections
/// </summary>
public class RecurringItemException
{
    public int Id { get; set; }

    // Which type of recurring item (Expense, Income, Transfer)
    public string ItemType { get; set; } = string.Empty; // "Expense", "Income", "Transfer"

    // The ID of the recurring item
    public int ItemId { get; set; }

    // The specific date to skip
    public DateTime SkipDate { get; set; }

    // For transfers: which account side to skip (nullable - if null, skip both sides)
    public int? AccountId { get; set; }

    // Optional reason for skipping
    public string? Reason { get; set; }

    // Foreign keys
    public int? BudgetPlanId { get; set; }

    // Audit fields
    public DateTime CreatedDate { get; set; }
    public bool IsActive { get; set; } = true;
}
