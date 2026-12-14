using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

/// <summary>
/// Audit row for a change to a real-budget expense amount.
/// Plan overlays do not write history.
/// </summary>
public class ExpenseAmountHistory : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public int ExpenseId { get; set; }
    public decimal OldAmount { get; set; }
    public decimal NewAmount { get; set; }
    public string Source { get; set; } = string.Empty;

    /// <summary>Comma-separated bank transaction ids that justified the change. Empty for a manual edit.</summary>
    public string BankTransactionIds { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }
}
