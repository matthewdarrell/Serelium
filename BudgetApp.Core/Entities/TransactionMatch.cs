using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Links one bank transaction to one scheduled expense occurrence.
/// At most one Applied or Proposed row per transaction and per occurrence.
/// A Rejected or Undone triple is kept so the matcher does not recreate it.
/// </summary>
public class TransactionMatch : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }

    public int BankTransactionId { get; set; }
    public string ItemType { get; set; } = "Expense";
    public int ItemId { get; set; }
    public DateOnly OccurrenceDate { get; set; }

    public string MatchKind { get; set; } = string.Empty;
    public decimal NameScore { get; set; }
    public decimal AmountDelta { get; set; }

    /// <summary>
    /// Set only when this match created the skip. A pre-existing manual skip stays null
    /// so undo does not remove it.
    /// </summary>
    public int? RecurringItemExceptionId { get; set; }

    public string Status { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public BankTransaction? BankTransaction { get; set; }
}
