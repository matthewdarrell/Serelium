using System.Text.Json.Serialization;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Core.Entities;

public class Transaction : IWorkspaceScoped
{
    public int Id { get; set; }
    public int WorkspaceId { get; set; }
    public decimal Amount { get; set; }
    public string Description { get; set; } = string.Empty;
    public DateTime TransactionDate { get; set; }
    public string TransactionType { get; set; } = string.Empty; // Income, Expense, Transfer
    public string? PaymentMethod { get; set; }
    public bool IsRecurring { get; set; }
    public DateTime CreatedDate { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedDate { get; set; }

    // Foreign keys
    public int CategoryId { get; set; }
    public int? AccountId { get; set; }
    public int? ExpenseId { get; set; } // Link to recurring expense if applicable
    public int? IncomeId { get; set; } // Link to recurring income if applicable
    public int? TransferId { get; set; } // Link to recurring transfer if applicable
    public int? TransferPairedId { get; set; } // Link to the paired transfer transaction (no cascade delete)

    /// <summary>
    /// In-memory link from a projected loan payment to the loan. Set on both the
    /// loan-side row and the paying-account debit. Not a database column
    /// (BudgetDbContext ignores it).
    /// </summary>
    public int? LoanAccountId { get; set; }

    /// <summary>
    /// In-memory scheduled day of a projected expense or income occurrence whose lock moved it
    /// to another payment day (TransactionDate). Skip, unlock, and matching key on this day.
    /// Not a database column (BudgetDbContext ignores it).
    /// </summary>
    public DateTime? ScheduledDate { get; set; }

    // Calculated balance fields (for projections)
    public decimal? CurrentBalance { get; set; } // Account balance after this transaction
    public decimal? StatementBalance { get; set; } // Statement balance after this transaction (credit cards only)

    // Navigation properties
    [JsonIgnore]
    public virtual Category Category { get; set; } = null!;
    [JsonIgnore]
    public virtual Account? Account { get; set; }
    [JsonIgnore]
    public virtual Expense? Expense { get; set; }
    [JsonIgnore]
    public virtual Income? Income { get; set; }
    [JsonIgnore]
    public virtual Transfer? Transfer { get; set; }
}
