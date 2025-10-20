using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class LoanService : ILoanService
{
    private readonly IUnitOfWork _unitOfWork;

    public LoanService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<IEnumerable<LoanAccount>> GetAllLoansAsync()
    {
        return await _unitOfWork.Accounts.GetAccountsByTypeAsync<LoanAccount>();
    }

    public async Task<IEnumerable<LoanAccount>> GetActiveLoansAsync()
    {
        return await _unitOfWork.Accounts.GetAccountsByTypeAsync<LoanAccount>();
    }

    public async Task<LoanAccount?> GetLoanByIdAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(id);
        return account as LoanAccount;
    }

    public async Task<LoanAccount?> GetLoanWithTransactionsAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetAccountWithTransactionsAsync(id);
        return account as LoanAccount;
    }

    public async Task<LoanAccount> CreateLoanAsync(LoanAccount loan)
    {
        loan.CreatedDate = DateTime.UtcNow;
        loan.IsActive = true;

        var createdLoan = await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();

        return createdLoan as LoanAccount ?? loan;
    }

    public async Task<LoanAccount> UpdateLoanAsync(LoanAccount loan)
    {
        loan.UpdatedDate = DateTime.UtcNow;

        await _unitOfWork.Accounts.UpdateAsync(loan);
        await _unitOfWork.SaveChangesAsync();

        return loan;
    }

    public async Task DeleteLoanAsync(int id)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(id);
        if (account is LoanAccount loan)
        {
            loan.IsActive = false;
            loan.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(loan);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task UpdateLoanBalanceAsync(int loanId, decimal newBalance)
    {
        var account = await _unitOfWork.Accounts.GetByIdAsync(loanId);
        if (account is LoanAccount loan)
        {
            loan.LoanBalance = newBalance;
            loan.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(loan);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<List<LoanPayment>> GetAmortizationScheduleAsync(int loanId, int maxPayments = 360)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return new List<LoanPayment>();

        return CalculateAmortizationSchedule(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            maxPayments);
    }

    public async Task<DateTime?> CalculatePayoffDateAsync(int loanId)
    {
        var schedule = await GetAmortizationScheduleAsync(loanId);
        return schedule.LastOrDefault()?.PaymentDate;
    }

    public async Task<int> CalculateNumberOfPaymentsAsync(int loanId)
    {
        var schedule = await GetAmortizationScheduleAsync(loanId);
        return schedule.Count;
    }

    public async Task<decimal> CalculateTotalInterestAsync(int loanId)
    {
        var schedule = await GetAmortizationScheduleAsync(loanId);
        return schedule.Sum(p => p.InterestPortion);
    }

    /// <summary>
    /// Calculates the complete amortization schedule for a loan
    /// </summary>
    private List<LoanPayment> CalculateAmortizationSchedule(
        decimal loanBalance,
        decimal monthlyPayment,
        decimal annualInterestRate,
        int paymentDay,
        int maxPayments)
    {
        var schedule = new List<LoanPayment>();
        var remainingBalance = loanBalance;
        var monthlyInterestRate = (annualInterestRate / 12) / 100; // Convert to monthly decimal rate
        var paymentNumber = 1;

        // Calculate first payment date
        var today = DateTime.Today;
        var nextPaymentDate = new DateTime(today.Year, today.Month, Math.Min(paymentDay, DateTime.DaysInMonth(today.Year, today.Month)));

        if (nextPaymentDate <= today)
        {
            nextPaymentDate = nextPaymentDate.AddMonths(1);
            if (paymentDay > DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month))
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month,
                    DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month));
            }
        }

        while (remainingBalance > 0.01m && paymentNumber <= maxPayments) // Stop when balance is effectively zero
        {
            // Calculate interest for this payment
            var interestPortion = remainingBalance * monthlyInterestRate;

            // Calculate principal portion
            var principalPortion = monthlyPayment - interestPortion;

            // Adjust final payment if needed
            var actualPayment = monthlyPayment;
            if (principalPortion >= remainingBalance)
            {
                // This is the final payment
                principalPortion = remainingBalance;
                actualPayment = principalPortion + interestPortion;
                remainingBalance = 0;
            }
            else
            {
                remainingBalance -= principalPortion;
            }

            schedule.Add(new LoanPayment
            {
                PaymentNumber = paymentNumber,
                PaymentDate = nextPaymentDate,
                PaymentAmount = actualPayment,
                InterestPortion = interestPortion,
                PrincipalPortion = principalPortion,
                RemainingBalance = remainingBalance
            });

            // Calculate next payment date
            nextPaymentDate = nextPaymentDate.AddMonths(1);
            if (paymentDay > DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month))
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month,
                    DateTime.DaysInMonth(nextPaymentDate.Year, nextPaymentDate.Month));
            }
            else
            {
                nextPaymentDate = new DateTime(nextPaymentDate.Year, nextPaymentDate.Month, paymentDay);
            }

            paymentNumber++;
        }

        return schedule;
    }
}
