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
}

/// <summary>
/// Represents a single loan payment in an amortization schedule
/// </summary>
public class LoanPayment
{
    public int PaymentNumber { get; set; }
    public DateTime PaymentDate { get; set; }
    public decimal PaymentAmount { get; set; }
    public decimal InterestPortion { get; set; }
    public decimal PrincipalPortion { get; set; }
    public decimal RemainingBalance { get; set; }
}
