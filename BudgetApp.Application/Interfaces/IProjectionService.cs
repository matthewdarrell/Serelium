using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public class ProjectionItem
{
    public DateTime Date { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public decimal RunningBalance { get; set; }
    public string Type { get; set; } = string.Empty; // Income, Expense, Transfer, Loan, Interest, StatementClose, Initial
    public string? AccountName { get; set; }

    // Credit card specific fields
    public decimal? CurrentDebt { get; set; }
    public decimal? StatementBalance { get; set; }
    public decimal? AvailableCredit { get; set; }
    public bool IsStatementClosingDay { get; set; }

    // Source item info for creating exceptions
    public int? SourceItemId { get; set; } // The ID of the expense/income/transfer
    public bool CanSkip { get; set; } // True if this can be skipped (not statement closing days)

    // Occurrence lock: a transfer side or loan payment at a fixed amount, or an expense or income
    // at a fixed amount and/or a different payment day. LockedAmount is the magnitude in effect.
    public bool IsLocked { get; set; }
    public decimal? LockedAmount { get; set; }

    // Date is the payment day. It is the scheduled day unless an expense or income lock moved the
    // occurrence; then OriginalDate holds the scheduled day. OccurrenceDate is always the scheduled
    // day: the key to send to skip, unskip, lock, and unlock. A past-due occurrence from the
    // look-back week (by payment day) that is not skipped or bank-matched has not posted yet,
    // so the balance walk applies it on today: EffectiveDate is today and IsPastDue is true.
    public DateTime? OriginalDate { get; set; }
    public DateTime OccurrenceDate => OriginalDate ?? Date;
    public DateTime EffectiveDate { get; set; }
    public bool IsPastDue { get; set; }
}

public class AccountProjectionSummary
{
    public decimal ProjectedBalance { get; set; }
    public bool WillOverdraft { get; set; }

    // Overdraft warning details (null when the account never goes negative in the window)
    public DateTime? FirstOverdraftDate { get; set; }    // first date the running balance drops below 0
    public decimal? FirstOverdraftAmount { get; set; }   // running balance on that date (negative)
    public DateTime? WorstOverdraftDate { get; set; }    // date of the deepest (most negative) balance
    public decimal? WorstOverdraftAmount { get; set; }   // most negative balance reached in the window

    // Sum of projected interest postings from today through the horizon (both >= 0)
    public decimal ProjectedInterestEarned { get; set; }   // checking/savings APY credits
    public decimal ProjectedInterestCharged { get; set; }  // credit-card APR charges
}

public interface IProjectionService
{
    Task<Dictionary<int, AccountProjectionSummary>> GetAllAccountProjectionSummariesAsync(int daysAhead);
    Task<IEnumerable<ProjectionItem>> GetAllAccountsProjectionAsync(int daysAhead = 365);
    Task<IEnumerable<ProjectionItem>> GetCashFlowProjectionAsync(int daysAhead = 365);
    Task<IEnumerable<ProjectionItem>> GetAccountProjectionAsync(int accountId, int daysAhead = 365);
    Task<decimal> GetProjectedBalanceAsync(int accountId, DateTime targetDate);
    Task<IEnumerable<ProjectionItem>> GetUpcomingBillsAsync(int daysAhead = 30);
    Task<bool> WillAccountOverdraftAsync(int accountId, int daysAhead = 30);
    Task<DateTime?> GetNextOverdraftDateAsync(int accountId, int daysAhead = 365);
    Task SkipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null, string? reason = null);
    Task UnskipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null);

    /// <summary>
    /// Locks one occurrence. occurrenceDate is the scheduled day. Transfer and Loan need accountId
    /// and amount and do not accept dateOverride. Expense and Income store accountId null (each
    /// has one account) and need amount, dateOverride, or both.
    /// </summary>
    Task LockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId, decimal? amount, string? reason = null, DateTime? dateOverride = null);
    Task UnlockProjectedAmountAsync(string itemType, int itemId, DateTime occurrenceDate, int? accountId);
}
