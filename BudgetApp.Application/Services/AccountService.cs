using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class AccountService : IAccountService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPlanContextService _planContext;
    private readonly IPlanOverlayService _overlay;

    public AccountService(IUnitOfWork unitOfWork, IPlanContextService planContext, IPlanOverlayService overlay)
    {
        _unitOfWork = unitOfWork;
        _planContext = planContext;
        _overlay = overlay;
    }

    public async Task<IEnumerable<Account>> GetAllAccountsAsync()
    {
        var all = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        return AccountListOrdering.Order(await MergeWithOverridesAsync(all));
    }

    public async Task<IEnumerable<Account>> GetActiveAccountsAsync()
    {
        var all = (await _unitOfWork.Accounts.GetAllAsync()).ToList();
        var merged = await MergeWithOverridesAsync(all);
        return AccountListOrdering.Order(merged.Where(a => a.IsActive));
    }

    public async Task<Account?> GetAccountByIdAsync(int id)
    {
        var entity = await _unitOfWork.Accounts.GetByIdAsync(id);
        if (entity == null) return null;
        return (await MergeWithOverridesAsync(new[] { entity })).FirstOrDefault();
    }

    public async Task<Account?> GetAccountWithTransactionsAsync(int id)
    {
        return await _unitOfWork.Accounts.GetAccountWithTransactionsAsync(id);
    }

    public async Task<Account> CreateAccountAsync(Account account)
    {
        account.CreatedDate = DateTime.UtcNow;
        account.IsActive = true;
        account.BudgetPlanId = _planContext.ActivePlanId;

        var createdAccount = await _unitOfWork.Accounts.AddAsync(account);
        await _unitOfWork.SaveChangesAsync();

        return createdAccount;
    }

    public async Task<Account> UpdateAccountAsync(Account account)
    {
        var existing = await _unitOfWork.Accounts.GetByIdAsync(account.Id);
        if (existing == null)
            throw new InvalidOperationException($"Account with ID {account.Id} not found.");

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            ApplyFieldsToEntity(existing, account);
            await _unitOfWork.Accounts.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return existing;
        }

        return await UpsertOverrideAsync(planId.Value, existing, account);
    }

    public async Task<Account?> UpdateCashBalanceAsync(int accountId, decimal balance)
    {
        var account = await GetAccountByIdAsync(accountId);
        if (account == null)
            return null;
        if (account is CreditCardAccount)
            throw new InvalidOperationException(
                "Credit card debt is updated with currentBalance (and optional statementBalance). Balance is available credit and is derived.");
        if (account is LoanAccount)
            throw new InvalidOperationException(
                "Loan principal is updated with loanBalance. Balance is the principal negated and is derived.");

        account.Balance = balance;
        return await UpdateAccountAsync(account);
    }

    public async Task<Account?> UpdateCreditCardBalancesAsync(int accountId, decimal? currentBalance, decimal? statementBalance)
    {
        if (currentBalance is null && statementBalance is null)
            throw new ArgumentException("Provide currentBalance, statementBalance, or both.");

        var account = await GetAccountByIdAsync(accountId);
        if (account == null)
            return null;
        if (account is not CreditCardAccount card)
            throw new InvalidOperationException("Account is not a credit card.");

        if (currentBalance.HasValue)
            card.CurrentBalance = currentBalance.Value;
        if (statementBalance.HasValue)
            card.StatementBalance = statementBalance.Value;

        AccountBalanceRules.ApplyCreditCardBalanceSemantics(card);
        return await UpdateAccountAsync(card);
    }

    public async Task<Account?> UpdateLoanPrincipalAsync(int accountId, decimal loanBalance)
    {
        var account = await GetAccountByIdAsync(accountId);
        if (account == null)
            return null;
        if (account is not LoanAccount loan)
            throw new InvalidOperationException("Account is not a loan.");

        loan.LoanBalance = loanBalance;
        loan.AccruedInterest = null;
        loan.BalanceAsOfDate = null;
        AccountBalanceRules.ApplyLoanBalanceSemantics(loan);
        return await UpdateAccountAsync(loan);
    }

    /// <summary>
    /// Sets principal by backing simple interest out of a payoff balance, counting days the way the loan's interest method does.
    /// Stores the accrued interest and the as-of date. Balance becomes the negated principal.
    /// </summary>
    public async Task<Account?> UpdateLoanFromPayoffAsync(int accountId, decimal payoffBalance, DateTime asOf)
    {
        var account = await GetAccountByIdAsync(accountId);
        if (account == null)
            return null;
        if (account is not LoanAccount loan)
            throw new InvalidOperationException("Account is not a loan.");

        var (principal, accrued) = LoanAmortizationCalculator.PrincipalFromPayoff(
            payoffBalance, loan.InterestRate, loan.PaymentDay, asOf, loan.StartDate, loan.FirstPaymentDate,
            loan.InterestMethod);
        loan.LoanBalance = principal;
        loan.AccruedInterest = accrued;
        loan.BalanceAsOfDate = DateTime.SpecifyKind(asOf.Date, DateTimeKind.Utc);
        AccountBalanceRules.ApplyLoanBalanceSemantics(loan);
        return await UpdateAccountAsync(loan);
    }

    public async Task DeleteAccountAsync(int id)
    {
        var existing = await _unitOfWork.Accounts.GetByIdAsync(id);
        if (existing == null) return;

        var planId = _planContext.ActivePlanId;

        if (planId == null || existing.BudgetPlanId == planId)
        {
            // Preserved original soft-delete behavior on real budget
            existing.IsActive = false;
            existing.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.Accounts.UpdateAsync(existing);
            await _unitOfWork.SaveChangesAsync();
            return;
        }

        var existingOverride = (await _unitOfWork.AccountOverrides.FindAsync(
            o => o.BudgetPlanId == planId.Value && o.AccountId == id)).FirstOrDefault();

        if (existingOverride == null)
        {
            await _unitOfWork.AccountOverrides.AddAsync(new AccountOverride
            {
                BudgetPlanId = planId.Value,
                AccountId = id,
                IsTombstone = true,
                OverriddenFields = string.Empty,
                CreatedDate = DateTime.UtcNow
            });
        }
        else
        {
            existingOverride.IsTombstone = true;
            existingOverride.UpdatedDate = DateTime.UtcNow;
            await _unitOfWork.AccountOverrides.UpdateAsync(existingOverride);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<decimal> GetTotalBalanceAsync()
    {
        var totals = await GetPortfolioTotalsAsync();
        return totals.NetWorth;
    }

    public async Task<PortfolioTotals> GetPortfolioTotalsAsync()
    {
        var accounts = await GetActiveAccountsAsync();
        return PortfolioBalanceRules.FromAccounts(accounts);
    }

    public async Task<bool> TransferFundsAsync(int fromAccountId, int toAccountId, decimal amount, string description)
    {
        if (amount <= 0)
            return false;

        try
        {
            await _unitOfWork.BeginTransactionAsync();

            var fromAccount = await _unitOfWork.Accounts.GetByIdAsync(fromAccountId);
            var toAccount = await _unitOfWork.Accounts.GetByIdAsync(toAccountId);

            if (fromAccount == null || toAccount == null)
                return false;

            if (fromAccount.Balance < amount)
                return false;

            fromAccount.Balance -= amount;
            fromAccount.UpdatedDate = DateTime.UtcNow;

            toAccount.Balance += amount;
            toAccount.UpdatedDate = DateTime.UtcNow;

            await _unitOfWork.Accounts.UpdateAsync(fromAccount);
            await _unitOfWork.Accounts.UpdateAsync(toAccount);

            var fromTransaction = new Transaction
            {
                AccountId = fromAccountId,
                Amount = -amount,
                Description = $"Transfer to {toAccount.Name}: {description}",
                CategoryId = 1,
                TransactionType = "Transfer",
                TransactionDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow
            };

            var toTransaction = new Transaction
            {
                AccountId = toAccountId,
                Amount = amount,
                Description = $"Transfer from {fromAccount.Name}: {description}",
                CategoryId = 1,
                TransactionType = "Transfer",
                TransactionDate = DateTime.UtcNow,
                CreatedDate = DateTime.UtcNow
            };

            await _unitOfWork.Transactions.AddAsync(fromTransaction);
            await _unitOfWork.Transactions.AddAsync(toTransaction);

            await _unitOfWork.SaveChangesAsync();
            await _unitOfWork.CommitTransactionAsync();

            return true;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync();
            return false;
        }
    }

    // ---- Overlay helpers ----

    private async Task<IReadOnlyList<Account>> MergeWithOverridesAsync(IList<Account> entities)
    {
        var planId = _planContext.ActivePlanId;
        if (planId == null) return (IReadOnlyList<Account>)entities;

        var reals = entities.Where(e => e.BudgetPlanId == null).ToList();
        var planOnly = entities.Where(e => e.BudgetPlanId == planId.Value).ToList();
        var overrides = (await _unitOfWork.AccountOverrides.GetAllAsync()).ToList();

        return _overlay.MergeAccounts(reals, planOnly, overrides);
    }

    private static void ApplyFieldsToEntity(Account target, Account incoming)
    {
        target.Name = incoming.Name;
        target.Balance = incoming.Balance;
        target.Description = incoming.Description;
        target.IsActive = incoming.IsActive;
        target.UpdatedDate = DateTime.UtcNow;

        if (target is CreditCardAccount existingCc && incoming is CreditCardAccount incomingCc)
        {
            existingCc.CreditLimit = incomingCc.CreditLimit;
            existingCc.CurrentBalance = incomingCc.CurrentBalance;
            existingCc.StatementBalance = incomingCc.StatementBalance;
            existingCc.LastStatementDate = incomingCc.LastStatementDate;
            existingCc.PaymentDate = incomingCc.PaymentDate;
            existingCc.StatementDay = incomingCc.StatementDay;
            existingCc.AutoPay = incomingCc.AutoPay;
            existingCc.FixedRemaining = incomingCc.FixedRemaining;
            existingCc.FlexibleRemaining = incomingCc.FlexibleRemaining;
            existingCc.PaymentsPending = incomingCc.PaymentsPending;
            existingCc.ProjectedBalance = incomingCc.ProjectedBalance;
            existingCc.AccruesInterest = incomingCc.AccruesInterest;
            existingCc.Apr = incomingCc.Apr;
            existingCc.InterestPostingDay = incomingCc.InterestPostingDay;
            existingCc.PromoAprEndDate = AsUtcDate(incomingCc.PromoAprEndDate);
        }
        else if (target is IInterestBearingDeposit existingDeposit && incoming is IInterestBearingDeposit incomingDeposit)
        {
            existingDeposit.Apy = incomingDeposit.Apy;
            existingDeposit.InterestPostingDay = incomingDeposit.InterestPostingDay;
        }
        else if (target is LoanAccount existingLoan && incoming is LoanAccount incomingLoan)
        {
            existingLoan.LoanBalance = incomingLoan.LoanBalance;
            existingLoan.MonthlyPayment = incomingLoan.MonthlyPayment;
            existingLoan.InterestRate = incomingLoan.InterestRate;
            existingLoan.PaymentDay = incomingLoan.PaymentDay;
            existingLoan.PaymentAccountId = incomingLoan.PaymentAccountId;
            existingLoan.OriginalAmount = incomingLoan.OriginalAmount;
            existingLoan.StartDate = incomingLoan.StartDate.HasValue
                ? DateTime.SpecifyKind(incomingLoan.StartDate.Value, DateTimeKind.Utc)
                : null;
            existingLoan.FirstPaymentDate = incomingLoan.FirstPaymentDate.HasValue
                ? DateTime.SpecifyKind(incomingLoan.FirstPaymentDate.Value, DateTimeKind.Utc)
                : null;
            existingLoan.MaturityDate = incomingLoan.MaturityDate.HasValue
                ? DateTime.SpecifyKind(incomingLoan.MaturityDate.Value, DateTimeKind.Utc)
                : null;
            existingLoan.AccruedInterest = incomingLoan.AccruedInterest;
            existingLoan.BalanceAsOfDate = incomingLoan.BalanceAsOfDate.HasValue
                ? DateTime.SpecifyKind(incomingLoan.BalanceAsOfDate.Value, DateTimeKind.Utc)
                : null;
            existingLoan.InterestMethod = LoanInterestMethods.Canonical(incomingLoan.InterestMethod);
            // Principal owed is LoanBalance. Balance stays the principal negated.
            AccountBalanceRules.ApplyLoanBalanceSemantics(existingLoan);
        }
    }

    private static DateTime? AsUtcDate(DateTime? value)
        => value.HasValue ? DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Utc) : null;

    private async Task<Account> UpsertOverrideAsync(int planId, Account real, Account incoming)
    {
        var existing = (await _unitOfWork.AccountOverrides.FindAsync(
            o => o.BudgetPlanId == planId && o.AccountId == real.Id)).FirstOrDefault();

        var ov = existing ?? new AccountOverride
        {
            BudgetPlanId = planId,
            AccountId = real.Id,
            CreatedDate = DateTime.UtcNow,
            OverriddenFields = string.Empty
        };

        ov.IsTombstone = false;

        var fields = PlanOverlayService.ParseOverriddenFields(ov.OverriddenFields);

        // Base Account fields
        PlanOverlayService.DiffField(real.Name, incoming.Name, nameof(Account.Name), fields, v => ov.Name = v);
        PlanOverlayService.DiffField(real.Balance, incoming.Balance, nameof(Account.Balance), fields, v => ov.Balance = v);
        PlanOverlayService.DiffField(real.Description, incoming.Description, nameof(Account.Description), fields, v => ov.Description = v);
        PlanOverlayService.DiffField(real.IsActive, incoming.IsActive, nameof(Account.IsActive), fields, v => ov.IsActive = v);

        // Subclass-specific fields — only diff for matching subclass pairs
        if (real is CreditCardAccount realCc && incoming is CreditCardAccount inCc)
        {
            PlanOverlayService.DiffField(realCc.CreditLimit, inCc.CreditLimit, nameof(CreditCardAccount.CreditLimit), fields, v => ov.CreditLimit = v);
            PlanOverlayService.DiffField(realCc.CurrentBalance, inCc.CurrentBalance, nameof(CreditCardAccount.CurrentBalance), fields, v => ov.CurrentBalance = v);
            PlanOverlayService.DiffField(realCc.StatementBalance, inCc.StatementBalance, nameof(CreditCardAccount.StatementBalance), fields, v => ov.StatementBalance = v);
            PlanOverlayService.DiffField(realCc.LastStatementDate, inCc.LastStatementDate, nameof(CreditCardAccount.LastStatementDate), fields, v => ov.LastStatementDate = v);
            PlanOverlayService.DiffField(realCc.FixedRemaining, inCc.FixedRemaining, nameof(CreditCardAccount.FixedRemaining), fields, v => ov.FixedRemaining = v);
            PlanOverlayService.DiffField(realCc.FlexibleRemaining, inCc.FlexibleRemaining, nameof(CreditCardAccount.FlexibleRemaining), fields, v => ov.FlexibleRemaining = v);
            PlanOverlayService.DiffField(realCc.PaymentsPending, inCc.PaymentsPending, nameof(CreditCardAccount.PaymentsPending), fields, v => ov.PaymentsPending = v);
            PlanOverlayService.DiffField(realCc.PaymentDate, inCc.PaymentDate, nameof(CreditCardAccount.PaymentDate), fields, v => ov.PaymentDate = v);
            PlanOverlayService.DiffField(realCc.StatementDay, inCc.StatementDay, nameof(CreditCardAccount.StatementDay), fields, v => ov.StatementDay = v);
            PlanOverlayService.DiffField(realCc.AutoPay, inCc.AutoPay, nameof(CreditCardAccount.AutoPay), fields, v => ov.AutoPay = v);
            PlanOverlayService.DiffField(realCc.ProjectedBalance, inCc.ProjectedBalance, nameof(CreditCardAccount.ProjectedBalance), fields, v => ov.ProjectedBalance = v);
            PlanOverlayService.DiffField(realCc.AccruesInterest, inCc.AccruesInterest, nameof(CreditCardAccount.AccruesInterest), fields, v => ov.AccruesInterest = v);
            PlanOverlayService.DiffField(realCc.Apr, inCc.Apr, nameof(CreditCardAccount.Apr), fields, v => ov.Apr = v);
            PlanOverlayService.DiffField(realCc.InterestPostingDay, inCc.InterestPostingDay, nameof(CreditCardAccount.InterestPostingDay), fields, v => ov.InterestPostingDay = v);
            PlanOverlayService.DiffField(realCc.PromoAprEndDate, AsUtcDate(inCc.PromoAprEndDate), nameof(CreditCardAccount.PromoAprEndDate), fields, v => ov.PromoAprEndDate = v);
        }
        else if (real is IInterestBearingDeposit realDeposit && incoming is IInterestBearingDeposit inDeposit)
        {
            PlanOverlayService.DiffField(realDeposit.Apy, inDeposit.Apy, nameof(IInterestBearingDeposit.Apy), fields, v => ov.Apy = v);
            PlanOverlayService.DiffField(realDeposit.InterestPostingDay, inDeposit.InterestPostingDay, nameof(IInterestBearingDeposit.InterestPostingDay), fields, v => ov.InterestPostingDay = v);
        }
        else if (real is LoanAccount realLoan && incoming is LoanAccount inLoan)
        {
            PlanOverlayService.DiffField(realLoan.LoanBalance, inLoan.LoanBalance, nameof(LoanAccount.LoanBalance), fields, v => ov.LoanBalance = v);
            PlanOverlayService.DiffField(realLoan.MonthlyPayment, inLoan.MonthlyPayment, nameof(LoanAccount.MonthlyPayment), fields, v => ov.MonthlyPayment = v);
            PlanOverlayService.DiffField(realLoan.InterestRate, inLoan.InterestRate, nameof(LoanAccount.InterestRate), fields, v => ov.InterestRate = v);
            PlanOverlayService.DiffField(realLoan.PaymentDay, inLoan.PaymentDay, nameof(LoanAccount.PaymentDay), fields, v => ov.PaymentDay = v);
            PlanOverlayService.DiffField(realLoan.PaymentAccountId, inLoan.PaymentAccountId, nameof(LoanAccount.PaymentAccountId), fields, v => ov.LoanPaymentAccountId = v);
        }

        ov.OverriddenFields = PlanOverlayService.SerializeOverriddenFields(fields);
        ov.UpdatedDate = DateTime.UtcNow;

        if (existing == null)
            await _unitOfWork.AccountOverrides.AddAsync(ov);
        else
            await _unitOfWork.AccountOverrides.UpdateAsync(ov);

        await _unitOfWork.SaveChangesAsync();

        return _overlay.MergeAccounts(new[] { real }, Array.Empty<Account>(), new[] { ov }).First();
    }
}
