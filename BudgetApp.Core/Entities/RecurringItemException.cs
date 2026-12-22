using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Tracks exceptions/skips for individual occurrences of recurring items
/// Used to mark specific dates when a recurring expense/income/transfer should not appear in projections
/// </summary>
public class RecurringItemException : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    // Which type of recurring item (Expense, Income, Transfer, Loan)
    public string ItemType { get; set; } = string.Empty; // "Expense", "Income", "Transfer", "Loan"

    // The ID of the recurring item
    public int ItemId { get; set; }

    // The specific date to skip
    public DateTime SkipDate { get; set; }

    // For transfers: which account side to skip (nullable - if null, skip both sides)
    public int? AccountId { get; set; }

    // When non-null, this exception locks the occurrence at the given amount instead of skipping it.
    public decimal? AmountOverride { get; set; }

    // Expense and Income only: the day the locked occurrence is actually paid. SkipDate stays the
    // scheduled day, so skip, unlock, and bank matching keep targeting the same occurrence.
    public DateTime? DateOverride { get; set; }

    // Both overrides null → skip. Either set → lock (keep the occurrence, override amount and/or date).
    public bool IsSkip => AmountOverride == null && DateOverride == null;
    public bool IsLock => !IsSkip;

    // Optional reason for skipping
    public string? Reason { get; set; }

    // Foreign keys
    public int? BudgetPlanId { get; set; }

    // Audit fields
    public DateTime CreatedDate { get; set; }
    public bool IsActive { get; set; } = true;
}
