using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface ILoanService
{
    Task<IEnumerable<LoanAccount>> GetAllLoansAsync();
    Task<IEnumerable<LoanAccount>> GetActiveLoansAsync();
    Task<LoanAccount?> GetLoanByIdAsync(int id);
    Task<LoanAccount?> GetLoanWithTransactionsAsync(int id);
    Task<LoanAccount> CreateLoanAsync(LoanAccount loan);
    Task<LoanAccount> UpdateLoanAsync(LoanAccount loan);
    Task DeleteLoanAsync(int id);
    Task UpdateLoanBalanceAsync(int loanId, decimal newBalance);

    // Amortization calculations
    Task<List<LoanPayment>> GetAmortizationScheduleAsync(int loanId, int maxPayments = 360);
    Task<DateTime?> CalculatePayoffDateAsync(int loanId);
    Task<int> CalculateNumberOfPaymentsAsync(int loanId);
    Task<decimal> CalculateTotalInterestAsync(int loanId);

    /// <summary>Active loans, or every loan in the workspace when <paramref name="includeInactive"/> is true.</summary>
    Task<IEnumerable<LoanAccount>> GetLoansAsync(bool includeInactive = false);

    /// <summary>Full remaining term (safety cap only). Null when the account is not a loan.</summary>
    Task<LoanSummary?> GetLoanSummaryAsync(int loanId, DateTime? asOf = null);

    /// <summary>
    /// Remaining schedule. <paramref name="maxPayments"/> truncates the list when set
    /// (the legacy amortization route). Null uses the safety cap only.
    /// </summary>
    Task<LoanAmortizationResult?> GetLoanScheduleAsync(int loanId, int? maxPayments = null, DateTime? asOf = null);

    /// <summary>
    /// Remaining schedule plus estimated past rows from the original terms.
    /// <paramref name="includePast"/> false leaves <see cref="LoanHistorySchedule.PastPayments"/> empty.
    /// </summary>
    Task<LoanHistorySchedule?> GetLoanHistoryAsync(int loanId, DateTime? asOf = null, bool includePast = true);

    /// <summary>Extra-payment comparison. Throws <see cref="ArgumentOutOfRangeException"/> when an amount is negative.</summary>
    Task<LoanWhatIfResult?> GetLoanWhatIfAsync(int loanId, decimal extraMonthly, decimal lumpSum, DateTime? asOf = null);
}
