using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public class ProjectionItem
{
    public DateTime Date { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public decimal RunningBalance { get; set; }
    public string Type { get; set; } = string.Empty; // Income, Expense, Transfer
    public string? AccountName { get; set; }

    // Credit card specific fields
    public decimal? CurrentDebt { get; set; }
    public decimal? StatementBalance { get; set; }
    public bool IsStatementClosingDay { get; set; }

    // Source item info for creating exceptions
    public int? SourceItemId { get; set; } // The ID of the expense/income/transfer
    public bool CanSkip { get; set; } // True if this can be skipped (not statement closing days)
}

public interface IProjectionService
{
    Task<IEnumerable<ProjectionItem>> GetCashFlowProjectionAsync(int daysAhead = 365);
    Task<IEnumerable<ProjectionItem>> GetAccountProjectionAsync(int accountId, int daysAhead = 365);
    Task<decimal> GetProjectedBalanceAsync(int accountId, DateTime targetDate);
    Task<IEnumerable<ProjectionItem>> GetUpcomingBillsAsync(int daysAhead = 30);
    Task<bool> WillAccountOverdraftAsync(int accountId, int daysAhead = 30);
    Task<DateTime?> GetNextOverdraftDateAsync(int accountId, int daysAhead = 365);
    Task SkipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null, string? reason = null);
    Task UnskipProjectedItemAsync(string itemType, int itemId, DateTime skipDate, int? accountId = null);
}
