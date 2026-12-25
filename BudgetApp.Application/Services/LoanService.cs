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
        NormalizeDates(loan);

        var createdLoan = await _unitOfWork.Accounts.AddAsync(loan);
        await _unitOfWork.SaveChangesAsync();

        return createdLoan as LoanAccount ?? loan;
    }

    public async Task<LoanAccount> UpdateLoanAsync(LoanAccount loan)
    {
        var existing = await GetLoanByIdAsync(loan.Id);
        if (existing == null)
            throw new InvalidOperationException($"Loan with ID {loan.Id} not found.");

        existing.Name = loan.Name;
        existing.Description = loan.Description;
        existing.IsActive = loan.IsActive;
        existing.LoanBalance = loan.LoanBalance;
        existing.MonthlyPayment = loan.MonthlyPayment;
        existing.InterestRate = loan.InterestRate;
        existing.PaymentDay = loan.PaymentDay;
        existing.PaymentAccountId = loan.PaymentAccountId;
        existing.OriginalAmount = loan.OriginalAmount;
        existing.StartDate = loan.StartDate;
        existing.FirstPaymentDate = loan.FirstPaymentDate;
        existing.MaturityDate = loan.MaturityDate;
        existing.AccruedInterest = loan.AccruedInterest;
        existing.BalanceAsOfDate = loan.BalanceAsOfDate;
        existing.InterestMethod = LoanInterestMethods.Canonical(loan.InterestMethod);
        AccountBalanceRules.ApplyLoanBalanceSemantics(existing);
        existing.UpdatedDate = DateTime.UtcNow;
        NormalizeDates(existing);

        await _unitOfWork.Accounts.UpdateAsync(existing);
        await _unitOfWork.SaveChangesAsync();

        return existing;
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
            loan.AccruedInterest = null;
            loan.BalanceAsOfDate = null;
            AccountBalanceRules.ApplyLoanBalanceSemantics(loan);
            loan.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(loan);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<List<LoanPayment>> GetAmortizationScheduleAsync(int loanId, int maxPayments = 360)
    {
        var schedule = await GetLoanScheduleAsync(loanId, maxPayments);
        return schedule?.Payments.ToList() ?? new List<LoanPayment>();
    }

    public async Task<DateTime?> CalculatePayoffDateAsync(int loanId)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return null;

        return FullTerm(loan).PayoffDate;
    }

    public async Task<int> CalculateNumberOfPaymentsAsync(int loanId)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return 0;

        return FullTerm(loan).PaymentCount ?? 0;
    }

    public async Task<decimal> CalculateTotalInterestAsync(int loanId)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return 0m;

        return FullTerm(loan).TotalInterest ?? 0m;
    }

    public async Task<IEnumerable<LoanAccount>> GetLoansAsync(bool includeInactive = false)
    {
        if (!includeInactive)
            return await GetActiveLoansAsync();

        var accounts = await _unitOfWork.Accounts.GetAllAsync();
        return accounts.OfType<LoanAccount>().OrderBy(l => l.Name).ToList();
    }

    public async Task<LoanSummary?> GetLoanSummaryAsync(int loanId, DateTime? asOf = null)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return null;

        var date = (asOf ?? DateTime.UtcNow).Date;
        var schedule = Calculate(loan, date);
        var history = LoanAmortizationCalculator.BuildHistory(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            date,
            loan.OriginalAmount,
            loan.StartDate,
            loan.InterestMethod,
            loan.AccruedInterest,
            loan.BalanceAsOfDate,
            includePast: false,
            firstPaymentDate: loan.FirstPaymentDate,
            maturityDate: loan.MaturityDate);
        var accrual = LoanAmortizationCalculator.DescribeAccrual(
            loan.LoanBalance,
            loan.InterestRate,
            loan.PaymentDay,
            date,
            loan.InterestMethod,
            loan.AccruedInterest,
            loan.BalanceAsOfDate,
            loan.StartDate,
            loan.FirstPaymentDate);
        var progress = LoanAmortizationCalculator.PaidOffProgress(loan.LoanBalance, loan.OriginalAmount);
        var estimate = LoanAmortizationCalculator.EstimateInterestPaidThisYear(
            loan.OriginalAmount,
            loan.StartDate,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            date,
            loan.InterestMethod,
            loan.FirstPaymentDate,
            loan.MaturityDate);
        LoanNextPayment? nextPayment = null;
        if (schedule.Payments.Count > 0)
        {
            var next = schedule.Payments[0];
            nextPayment = new LoanNextPayment
            {
                Date = next.PaymentDate,
                Amount = next.PaymentAmount,
                Interest = next.InterestPortion,
                Principal = next.PrincipalPortion
            };
        }

        LoanFinalPayment? finalPayment = null;
        if (schedule.PaysOff && !schedule.PaidOffImmediately && schedule.Payments.Count > 0)
        {
            var last = schedule.Payments[^1];
            finalPayment = new LoanFinalPayment
            {
                Date = last.PaymentDate,
                Amount = last.PaymentAmount
            };
        }

        var firstPayment = LoanAmortizationCalculator.EffectiveFirstPayment(
            loan.StartDate, loan.FirstPaymentDate, loan.PaymentDay);

        string? paymentAccountName = null;
        if (loan.PaymentAccountId is int paymentAccountId)
        {
            var paying = await _unitOfWork.Accounts.GetByIdAsync(paymentAccountId);
            paymentAccountName = paying?.Name;
        }

        return new LoanSummary
        {
            LoanId = loan.Id,
            Name = loan.Name,
            IsActive = loan.IsActive,
            LoanBalance = loan.LoanBalance,
            Principal = accrual.Principal,
            AccruedInterest = accrual.AccruedInterest,
            AccruedInterestEstimated = accrual.AccruedInterestEstimated,
            BalanceAsOfDate = accrual.BalanceAsOfDate,
            PayoffBalance = accrual.PayoffBalance,
            InterestMethod = accrual.InterestMethod,
            NextPayment = nextPayment,
            FinalPayment = finalPayment,
            FirstPaymentDate = firstPayment.Date,
            FirstPaymentDateStored = firstPayment.Stored,
            MaturityDate = loan.MaturityDate,
            InterestRate = loan.InterestRate,
            MonthlyPayment = loan.MonthlyPayment,
            PaymentDay = loan.PaymentDay,
            PaymentAccountId = loan.PaymentAccountId,
            PaymentAccountName = paymentAccountName,
            NextPaymentDate = schedule.NextPaymentDate,
            PayoffDate = schedule.PayoffDate,
            PaymentsLeft = schedule.PaymentCount,
            TotalInterestLeft = schedule.TotalInterest,
            TotalLifetimeInterest = history.TotalLifetimeInterest,
            TotalLifetimeInterestNote = history.TotalLifetimeInterestNote,
            TotalLeftToPay = schedule.TotalPaid,
            OriginalAmount = loan.OriginalAmount,
            StartDate = loan.StartDate,
            PrincipalPaid = progress.PrincipalPaid,
            PercentPaidOff = progress.PercentPaidOff,
            InterestPaidThisYearEstimate = estimate.Amount,
            InterestPaidThisYearNote = estimate.Note,
            NeverPaysOff = schedule.NeverPaysOff,
            HitSafetyCap = schedule.HitSafetyCap,
            Warnings = LoanAmortizationCalculator.BuildWarnings(
                loan.LoanBalance,
                loan.MonthlyPayment,
                loan.InterestRate,
                loan.PaymentDay,
                loan.PaymentAccountId,
                loan.OriginalAmount,
                loan.StartDate,
                date,
                schedule,
                loan.InterestMethod,
                loan.AccruedInterest,
                loan.BalanceAsOfDate,
                loan.FirstPaymentDate,
                loan.MaturityDate),
            AsOf = date
        };
    }

    public async Task<LoanAmortizationResult?> GetLoanScheduleAsync(int loanId, int? maxPayments = null, DateTime? asOf = null)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return null;

        return Calculate(loan, (asOf ?? DateTime.UtcNow).Date, maxPayments: maxPayments);
    }

    public async Task<LoanWhatIfResult?> GetLoanWhatIfAsync(int loanId, decimal extraMonthly, decimal lumpSum, DateTime? asOf = null)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return null;

        var date = (asOf ?? DateTime.UtcNow).Date;
        var anchors = AnchorsFor(loan, date);
        return LoanAmortizationCalculator.Compare(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            date,
            extraMonthly,
            lumpSum,
            loan.InterestMethod,
            loan.AccruedInterest,
            loan.BalanceAsOfDate,
            loan.MaturityDate,
            anchors.FirstPayment,
            anchors.AccrualStart);
    }

    public Task<LoanHistorySchedule?> GetLoanHistoryAsync(int loanId, DateTime? asOf = null, bool includePast = true)
    {
        return GetLoanHistoryCoreAsync(loanId, asOf, includePast);
    }

    private async Task<LoanHistorySchedule?> GetLoanHistoryCoreAsync(int loanId, DateTime? asOf, bool includePast)
    {
        var loan = await GetLoanByIdAsync(loanId);
        if (loan == null)
            return null;

        return LoanAmortizationCalculator.BuildHistory(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            (asOf ?? DateTime.UtcNow).Date,
            loan.OriginalAmount,
            loan.StartDate,
            loan.InterestMethod,
            loan.AccruedInterest,
            loan.BalanceAsOfDate,
            includePast,
            loan.FirstPaymentDate,
            loan.MaturityDate);
    }

    private static LoanAmortizationResult FullTerm(LoanAccount loan) =>
        Calculate(loan, DateTime.UtcNow.Date);

    private static LoanAmortizationResult Calculate(LoanAccount loan, DateTime asOf, int? maxPayments = null)
    {
        var anchors = AnchorsFor(loan, asOf);
        return LoanAmortizationCalculator.Calculate(
            loan.LoanBalance,
            loan.MonthlyPayment,
            loan.InterestRate,
            loan.PaymentDay,
            asOf,
            maxPayments: maxPayments,
            interestMethod: loan.InterestMethod,
            accruedInterest: loan.AccruedInterest,
            balanceAsOfDate: loan.BalanceAsOfDate,
            maturityDate: loan.MaturityDate,
            firstPaymentDate: anchors.FirstPayment,
            accrualStart: anchors.AccrualStart);
    }

    /// <summary>
    /// Remaining schedules use the contractual first payment only while it is still ahead of as-of.
    /// Interest before that date accrues from the start date unless a stored accrual pair is set.
    /// </summary>
    private readonly record struct ScheduleAnchors(DateTime? FirstPayment, DateTime? AccrualStart);

    private static ScheduleAnchors AnchorsFor(LoanAccount loan, DateTime asOf)
    {
        var first = LoanAmortizationCalculator.EffectiveFirstPayment(
            loan.StartDate, loan.FirstPaymentDate, loan.PaymentDay).Date;
        if (first is DateTime due && LoanAmortizationCalculator.PaymentIsAhead(due, asOf, loan.InterestMethod))
            return new ScheduleAnchors(due, loan.StartDate);
        return new ScheduleAnchors(null, null);
    }

    private static void NormalizeDates(LoanAccount loan)
    {
        loan.StartDate = ToUtc(loan.StartDate);
        loan.FirstPaymentDate = ToUtc(loan.FirstPaymentDate);
        loan.MaturityDate = ToUtc(loan.MaturityDate);
        loan.BalanceAsOfDate = ToUtc(loan.BalanceAsOfDate);
        loan.InterestMethod = LoanInterestMethods.Canonical(loan.InterestMethod);
    }

    private static DateTime? ToUtc(DateTime? value) =>
        value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
