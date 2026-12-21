using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Services;

public class PlanOverlayService : IPlanOverlayService
{
    /// <summary>
    /// Parses the CSV of overridden field names into a case-insensitive set.
    /// </summary>
    public static HashSet<string> ParseOverriddenFields(string? csv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv)) return set;

        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            set.Add(part);
        }
        return set;
    }

    /// <summary>
    /// Serializes a set of overridden field names to CSV form for storage.
    /// </summary>
    public static string SerializeOverriddenFields(IEnumerable<string> fields)
    {
        return string.Join(",", fields.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Diff helper for non-nullable struct fields (bool, decimal, int, DateTime).
    /// If incoming == real, removes fieldName from overrides and nulls the column.
    /// If incoming != real, adds fieldName to overrides and writes the incoming value to the column.
    /// </summary>
    public static void DiffField<TValue>(TValue realValue, TValue incomingValue, string fieldName, HashSet<string> fields, Action<TValue?> setColumn) where TValue : struct
    {
        if (EqualityComparer<TValue>.Default.Equals(realValue, incomingValue))
        {
            fields.Remove(fieldName);
            setColumn(default);
        }
        else
        {
            fields.Add(fieldName);
            setColumn(incomingValue);
        }
    }

    /// <summary>
    /// Diff helper for nullable struct fields (DateTime?, decimal?, int?).
    /// </summary>
    public static void DiffField<TValue>(TValue? realValue, TValue? incomingValue, string fieldName, HashSet<string> fields, Action<TValue?> setColumn) where TValue : struct
    {
        if (Nullable.Equals(realValue, incomingValue))
        {
            fields.Remove(fieldName);
            setColumn(null);
        }
        else
        {
            fields.Add(fieldName);
            setColumn(incomingValue);
        }
    }

    /// <summary>
    /// Diff helper for nullable reference fields (string?).
    /// </summary>
    public static void DiffField(string? realValue, string? incomingValue, string fieldName, HashSet<string> fields, Action<string?> setColumn)
    {
        if (string.Equals(realValue, incomingValue, StringComparison.Ordinal))
        {
            fields.Remove(fieldName);
            setColumn(null);
        }
        else
        {
            fields.Add(fieldName);
            setColumn(incomingValue);
        }
    }

    // ---- Merge methods ----
    // IMPORTANT: every entity returned is a fresh clone, never a tracked EF instance. This protects
    // callers (and EF's change tracker) from accidental writes when the UI mutates a "merged" view.

    public IReadOnlyList<Expense> MergeExpenses(
        IEnumerable<Expense> reals,
        IEnumerable<Expense> planOnly,
        IEnumerable<ExpenseOverride> overrides)
        => MergeExpenses(reals, planOnly, overrides, null, null);

    /// <summary>
    /// Merges with explicit navigation-property hydration. Pass non-null lookups to populate
    /// Category and PaymentAccount on the returned clones (UI display binds to these).
    /// </summary>
    public IReadOnlyList<Expense> MergeExpenses(
        IEnumerable<Expense> reals,
        IEnumerable<Expense> planOnly,
        IEnumerable<ExpenseOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById)
    {
        var overrideByExpenseId = overrides.ToDictionary(o => o.ExpenseId);
        var result = new List<Expense>();

        foreach (var real in reals)
        {
            if (!overrideByExpenseId.TryGetValue(real.Id, out var ov))
            {
                result.Add(HydrateExpenseNav(CloneExpense(real), categoriesById, accountsById));
                continue;
            }

            if (ov.IsTombstone)
                continue;

            result.Add(HydrateExpenseNav(ApplyExpenseOverride(real, ov), categoriesById, accountsById));
        }

        foreach (var po in planOnly) result.Add(HydrateExpenseNav(CloneExpense(po), categoriesById, accountsById));
        return result;
    }

    private static Expense HydrateExpenseNav(Expense e, IReadOnlyDictionary<int, Category>? cats, IReadOnlyDictionary<int, Account>? accts)
    {
        if (cats != null && cats.TryGetValue(e.CategoryId, out var cat)) e.Category = cat;
        if (accts != null && e.PaymentAccountId.HasValue && accts.TryGetValue(e.PaymentAccountId.Value, out var acct)) e.PaymentAccount = acct;
        return e;
    }

    public IReadOnlyList<Income> MergeIncomes(
        IEnumerable<Income> reals,
        IEnumerable<Income> planOnly,
        IEnumerable<IncomeOverride> overrides)
        => MergeIncomes(reals, planOnly, overrides, null, null);

    public IReadOnlyList<Income> MergeIncomes(
        IEnumerable<Income> reals,
        IEnumerable<Income> planOnly,
        IEnumerable<IncomeOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById)
    {
        var overrideByIncomeId = overrides.ToDictionary(o => o.IncomeId);
        var result = new List<Income>();

        foreach (var real in reals)
        {
            if (!overrideByIncomeId.TryGetValue(real.Id, out var ov))
            {
                result.Add(HydrateIncomeNav(CloneIncome(real), categoriesById, accountsById));
                continue;
            }

            if (ov.IsTombstone)
                continue;

            result.Add(HydrateIncomeNav(ApplyIncomeOverride(real, ov), categoriesById, accountsById));
        }

        foreach (var po in planOnly) result.Add(HydrateIncomeNav(CloneIncome(po), categoriesById, accountsById));
        return result;
    }

    private static Income HydrateIncomeNav(Income e, IReadOnlyDictionary<int, Category>? cats, IReadOnlyDictionary<int, Account>? accts)
    {
        if (cats != null && cats.TryGetValue(e.CategoryId, out var cat)) e.Category = cat;
        if (accts != null && e.DepositAccountId.HasValue && accts.TryGetValue(e.DepositAccountId.Value, out var acct)) e.DepositAccount = acct;
        return e;
    }

    public IReadOnlyList<Transfer> MergeTransfers(
        IEnumerable<Transfer> reals,
        IEnumerable<Transfer> planOnly,
        IEnumerable<TransferOverride> overrides)
        => MergeTransfers(reals, planOnly, overrides, null, null);

    public IReadOnlyList<Transfer> MergeTransfers(
        IEnumerable<Transfer> reals,
        IEnumerable<Transfer> planOnly,
        IEnumerable<TransferOverride> overrides,
        IReadOnlyDictionary<int, Category>? categoriesById,
        IReadOnlyDictionary<int, Account>? accountsById)
    {
        var overrideByTransferId = overrides.ToDictionary(o => o.TransferId);
        var result = new List<Transfer>();

        foreach (var real in reals)
        {
            if (!overrideByTransferId.TryGetValue(real.Id, out var ov))
            {
                result.Add(HydrateTransferNav(CloneTransfer(real), categoriesById, accountsById));
                continue;
            }

            if (ov.IsTombstone)
                continue;

            result.Add(HydrateTransferNav(ApplyTransferOverride(real, ov), categoriesById, accountsById));
        }

        foreach (var po in planOnly) result.Add(HydrateTransferNav(CloneTransfer(po), categoriesById, accountsById));
        return result;
    }

    private static Transfer HydrateTransferNav(Transfer e, IReadOnlyDictionary<int, Category>? cats, IReadOnlyDictionary<int, Account>? accts)
    {
        if (cats != null && cats.TryGetValue(e.CategoryId, out var cat)) e.Category = cat;
        if (accts != null)
        {
            if (e.FromAccountId.HasValue && accts.TryGetValue(e.FromAccountId.Value, out var fa)) e.FromAccount = fa;
            if (e.ToAccountId.HasValue && accts.TryGetValue(e.ToAccountId.Value, out var ta)) e.ToAccount = ta;
        }
        return e;
    }

    public IReadOnlyList<Account> MergeAccounts(
        IEnumerable<Account> reals,
        IEnumerable<Account> planOnly,
        IEnumerable<AccountOverride> overrides)
    {
        var overrideByAccountId = overrides.ToDictionary(o => o.AccountId);
        var result = new List<Account>();

        foreach (var real in reals)
        {
            if (!overrideByAccountId.TryGetValue(real.Id, out var ov))
            {
                result.Add(CloneAccount(real));
                continue;
            }

            if (ov.IsTombstone)
                continue;

            result.Add(ApplyAccountOverride(real, ov));
        }

        foreach (var po in planOnly) result.Add(CloneAccount(po));
        return result;
    }

    public IReadOnlyList<RecurringItemException> MergeExceptions(
        IEnumerable<RecurringItemException> reals,
        IEnumerable<RecurringItemException> planOnly)
    {
        var result = new List<RecurringItemException>();
        var seenKeys = new HashSet<(string, int, DateTime, int?)>();

        foreach (var real in reals)
        {
            seenKeys.Add((real.ItemType, real.ItemId, real.SkipDate.Date, real.AccountId));
            result.Add(real);
        }

        // Real exceptions are authoritative: a plan row is kept only when its occurrence is not
        // already excepted on the real budget.
        foreach (var po in planOnly)
        {
            if (seenKeys.Add((po.ItemType, po.ItemId, po.SkipDate.Date, po.AccountId)))
                result.Add(po);
        }

        return result;
    }

    // ---- Per-entity merge helpers ----

    private static Expense ApplyExpenseOverride(Expense real, ExpenseOverride ov)
    {
        var fields = ParseOverriddenFields(ov.OverriddenFields);
        var merged = CloneExpense(real);

        if (fields.Contains(nameof(Expense.Name)) && ov.Name != null) merged.Name = ov.Name;
        if (fields.Contains(nameof(Expense.Description)) && ov.Description != null) merged.Description = ov.Description;
        if (fields.Contains(nameof(Expense.Amount)) && ov.Amount.HasValue) merged.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Expense.StartDate)) && ov.StartDate.HasValue) merged.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Expense.EndDate))) merged.EndDate = ov.EndDate; // nullable: respects null-override
        if (fields.Contains(nameof(Expense.Frequency)) && ov.Frequency != null) merged.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Expense.FrequencyInterval))) merged.FrequencyInterval = ov.FrequencyInterval; // nullable: respects null-override
        if (fields.Contains(nameof(Expense.ExpenseType)) && ov.ExpenseType != null) merged.ExpenseType = ov.ExpenseType;
        if (fields.Contains(nameof(Expense.AutoPay)) && ov.AutoPay.HasValue) merged.AutoPay = ov.AutoPay.Value;
        if (fields.Contains(nameof(Expense.IsActive)) && ov.IsActive.HasValue) merged.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Expense.CategoryId)) && ov.CategoryId.HasValue) merged.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Expense.PaymentAccountId))) merged.PaymentAccountId = ov.PaymentAccountId; // nullable FK

        return merged;
    }

    private static Income ApplyIncomeOverride(Income real, IncomeOverride ov)
    {
        var fields = ParseOverriddenFields(ov.OverriddenFields);
        var merged = CloneIncome(real);

        if (fields.Contains(nameof(Income.Name)) && ov.Name != null) merged.Name = ov.Name;
        if (fields.Contains(nameof(Income.Description)) && ov.Description != null) merged.Description = ov.Description;
        if (fields.Contains(nameof(Income.Amount)) && ov.Amount.HasValue) merged.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Income.StartDate)) && ov.StartDate.HasValue) merged.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Income.EndDate))) merged.EndDate = ov.EndDate;
        if (fields.Contains(nameof(Income.Frequency)) && ov.Frequency != null) merged.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Income.FrequencyInterval))) merged.FrequencyInterval = ov.FrequencyInterval; // nullable: respects null-override
        if (fields.Contains(nameof(Income.IsAutoPay)) && ov.IsAutoPay.HasValue) merged.IsAutoPay = ov.IsAutoPay.Value;
        if (fields.Contains(nameof(Income.IsActive)) && ov.IsActive.HasValue) merged.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Income.CategoryId)) && ov.CategoryId.HasValue) merged.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Income.DepositAccountId))) merged.DepositAccountId = ov.DepositAccountId;

        return merged;
    }

    private static Transfer ApplyTransferOverride(Transfer real, TransferOverride ov)
    {
        var fields = ParseOverriddenFields(ov.OverriddenFields);
        var merged = CloneTransfer(real);

        if (fields.Contains(nameof(Transfer.Name)) && ov.Name != null) merged.Name = ov.Name;
        if (fields.Contains(nameof(Transfer.Description)) && ov.Description != null) merged.Description = ov.Description;
        if (fields.Contains(nameof(Transfer.Amount)) && ov.Amount.HasValue) merged.Amount = ov.Amount.Value;
        if (fields.Contains(nameof(Transfer.StartDate)) && ov.StartDate.HasValue) merged.StartDate = ov.StartDate.Value;
        if (fields.Contains(nameof(Transfer.EndDate))) merged.EndDate = ov.EndDate;
        if (fields.Contains(nameof(Transfer.Frequency)) && ov.Frequency != null) merged.Frequency = ov.Frequency;
        if (fields.Contains(nameof(Transfer.FrequencyInterval))) merged.FrequencyInterval = ov.FrequencyInterval; // nullable: respects null-override
        if (fields.Contains(nameof(Transfer.Notes)) && ov.Notes != null) merged.Notes = ov.Notes;
        if (fields.Contains(nameof(Transfer.IsAutoPay)) && ov.IsAutoPay.HasValue) merged.IsAutoPay = ov.IsAutoPay.Value;
        if (fields.Contains(nameof(Transfer.UseDynamicAmount)) && ov.UseDynamicAmount.HasValue) merged.UseDynamicAmount = ov.UseDynamicAmount.Value;
        if (fields.Contains(nameof(Transfer.DynamicAmountType))) merged.DynamicAmountType = ov.DynamicAmountType;
        if (fields.Contains(nameof(Transfer.IsActive)) && ov.IsActive.HasValue) merged.IsActive = ov.IsActive.Value;
        if (fields.Contains(nameof(Transfer.CategoryId)) && ov.CategoryId.HasValue) merged.CategoryId = ov.CategoryId.Value;
        if (fields.Contains(nameof(Transfer.FromAccountId))) merged.FromAccountId = ov.FromAccountId;
        if (fields.Contains(nameof(Transfer.ToAccountId))) merged.ToAccountId = ov.ToAccountId;

        return merged;
    }

    private static Account ApplyAccountOverride(Account real, AccountOverride ov)
    {
        var fields = ParseOverriddenFields(ov.OverriddenFields);
        var merged = CloneAccount(real);

        // Base Account fields apply to every subclass
        if (fields.Contains(nameof(Account.Name)) && ov.Name != null) merged.Name = ov.Name;
        if (fields.Contains(nameof(Account.Balance)) && ov.Balance.HasValue) merged.Balance = ov.Balance.Value;
        if (fields.Contains(nameof(Account.Description))) merged.Description = ov.Description;
        if (fields.Contains(nameof(Account.IsActive)) && ov.IsActive.HasValue) merged.IsActive = ov.IsActive.Value;

        // Subclass-specific fields only apply to the matching subclass
        switch (merged)
        {
            case CreditCardAccount cc:
                if (fields.Contains(nameof(CreditCardAccount.CreditLimit))) cc.CreditLimit = ov.CreditLimit;
                if (fields.Contains(nameof(CreditCardAccount.CurrentBalance)) && ov.CurrentBalance.HasValue) cc.CurrentBalance = ov.CurrentBalance.Value;
                if (fields.Contains(nameof(CreditCardAccount.StatementBalance)) && ov.StatementBalance.HasValue) cc.StatementBalance = ov.StatementBalance.Value;
                if (fields.Contains(nameof(CreditCardAccount.LastStatementDate))) cc.LastStatementDate = ov.LastStatementDate;
                if (fields.Contains(nameof(CreditCardAccount.FixedRemaining)) && ov.FixedRemaining.HasValue) cc.FixedRemaining = ov.FixedRemaining.Value;
                if (fields.Contains(nameof(CreditCardAccount.FlexibleRemaining)) && ov.FlexibleRemaining.HasValue) cc.FlexibleRemaining = ov.FlexibleRemaining.Value;
                if (fields.Contains(nameof(CreditCardAccount.PaymentsPending)) && ov.PaymentsPending.HasValue) cc.PaymentsPending = ov.PaymentsPending.Value;
                if (fields.Contains(nameof(CreditCardAccount.PaymentDate)) && ov.PaymentDate.HasValue) cc.PaymentDate = ov.PaymentDate.Value;
                if (fields.Contains(nameof(CreditCardAccount.StatementDay)) && ov.StatementDay.HasValue) cc.StatementDay = ov.StatementDay.Value;
                if (fields.Contains(nameof(CreditCardAccount.AutoPay)) && ov.AutoPay.HasValue) cc.AutoPay = ov.AutoPay.Value;
                if (fields.Contains(nameof(CreditCardAccount.ProjectedBalance)) && ov.ProjectedBalance.HasValue) cc.ProjectedBalance = ov.ProjectedBalance.Value;
                if (fields.Contains(nameof(CreditCardAccount.AccruesInterest)) && ov.AccruesInterest.HasValue) cc.AccruesInterest = ov.AccruesInterest.Value;
                if (fields.Contains(nameof(CreditCardAccount.Apr))) cc.Apr = ov.Apr;
                if (fields.Contains(nameof(CreditCardAccount.InterestPostingDay))) cc.InterestPostingDay = ov.InterestPostingDay;
                if (fields.Contains(nameof(CreditCardAccount.PromoAprEndDate))) cc.PromoAprEndDate = ov.PromoAprEndDate;
                break;

            case IInterestBearingDeposit deposit:
                if (fields.Contains(nameof(IInterestBearingDeposit.Apy))) deposit.Apy = ov.Apy;
                if (fields.Contains(nameof(IInterestBearingDeposit.InterestPostingDay))) deposit.InterestPostingDay = ov.InterestPostingDay;
                break;

            case LoanAccount loan:
                if (fields.Contains(nameof(LoanAccount.LoanBalance)) && ov.LoanBalance.HasValue) loan.LoanBalance = ov.LoanBalance.Value;
                if (fields.Contains(nameof(LoanAccount.MonthlyPayment)) && ov.MonthlyPayment.HasValue) loan.MonthlyPayment = ov.MonthlyPayment.Value;
                if (fields.Contains(nameof(LoanAccount.InterestRate)) && ov.InterestRate.HasValue) loan.InterestRate = ov.InterestRate.Value;
                if (fields.Contains(nameof(LoanAccount.PaymentDay)) && ov.PaymentDay.HasValue) loan.PaymentDay = ov.PaymentDay.Value;
                if (fields.Contains(nameof(LoanAccount.PaymentAccountId))) loan.PaymentAccountId = ov.LoanPaymentAccountId;
                break;
        }

        return merged;
    }

    // ---- Clone helpers (shallow clone of overridable fields only) ----

    private static Expense CloneExpense(Expense src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Description = src.Description,
        Amount = src.Amount,
        StartDate = src.StartDate,
        EndDate = src.EndDate,
        Frequency = src.Frequency,
        FrequencyInterval = src.FrequencyInterval,
        ExpenseType = src.ExpenseType,
        AutoPay = src.AutoPay,
        IsActive = src.IsActive,
        CreatedDate = src.CreatedDate,
        UpdatedDate = src.UpdatedDate,
        CategoryId = src.CategoryId,
        PaymentAccountId = src.PaymentAccountId,
        AmountPolicy = string.IsNullOrWhiteSpace(src.AmountPolicy) ? AmountPolicies.Unset : src.AmountPolicy,
        MatchAlias = src.MatchAlias,
        BudgetPlanId = src.BudgetPlanId,
        Category = src.Category!, // navigation populated by EF fixup on the source; UI binds to .Category?.Name
        PaymentAccount = src.PaymentAccount
    };

    private static Income CloneIncome(Income src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Description = src.Description,
        Amount = src.Amount,
        StartDate = src.StartDate,
        EndDate = src.EndDate,
        Frequency = src.Frequency,
        FrequencyInterval = src.FrequencyInterval,
        IsAutoPay = src.IsAutoPay,
        IsActive = src.IsActive,
        CreatedDate = src.CreatedDate,
        UpdatedDate = src.UpdatedDate,
        CategoryId = src.CategoryId,
        DepositAccountId = src.DepositAccountId,
        BudgetPlanId = src.BudgetPlanId,
        Category = src.Category!,
        DepositAccount = src.DepositAccount
    };

    private static Transfer CloneTransfer(Transfer src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Description = src.Description,
        Amount = src.Amount,
        StartDate = src.StartDate,
        EndDate = src.EndDate,
        Frequency = src.Frequency,
        FrequencyInterval = src.FrequencyInterval,
        Notes = src.Notes,
        IsAutoPay = src.IsAutoPay,
        UseDynamicAmount = src.UseDynamicAmount,
        DynamicAmountType = src.DynamicAmountType,
        IsActive = src.IsActive,
        CreatedDate = src.CreatedDate,
        UpdatedDate = src.UpdatedDate,
        CategoryId = src.CategoryId,
        FromAccountId = src.FromAccountId,
        ToAccountId = src.ToAccountId,
        BudgetPlanId = src.BudgetPlanId,
        Category = src.Category!,
        FromAccount = src.FromAccount,
        ToAccount = src.ToAccount
    };

    private static Account CloneAccount(Account src) => src switch
    {
        CreditCardAccount cc => new CreditCardAccount
        {
            Id = cc.Id, Name = cc.Name, Balance = cc.Balance, Description = cc.Description,
            IsActive = cc.IsActive, CreatedDate = cc.CreatedDate, UpdatedDate = cc.UpdatedDate,
            BudgetPlanId = cc.BudgetPlanId,
            CreditLimit = cc.CreditLimit, CurrentBalance = cc.CurrentBalance,
            StatementBalance = cc.StatementBalance, LastStatementDate = cc.LastStatementDate,
            FixedRemaining = cc.FixedRemaining, FlexibleRemaining = cc.FlexibleRemaining,
            PaymentsPending = cc.PaymentsPending, PaymentDate = cc.PaymentDate,
            StatementDay = cc.StatementDay, AutoPay = cc.AutoPay,
            ProjectedBalance = cc.ProjectedBalance,
            AccruesInterest = cc.AccruesInterest, Apr = cc.Apr,
            InterestPostingDay = cc.InterestPostingDay, PromoAprEndDate = cc.PromoAprEndDate
        },
        LoanAccount loan => new LoanAccount
        {
            Id = loan.Id, Name = loan.Name, Balance = loan.Balance, Description = loan.Description,
            IsActive = loan.IsActive, CreatedDate = loan.CreatedDate, UpdatedDate = loan.UpdatedDate,
            BudgetPlanId = loan.BudgetPlanId,
            LoanBalance = loan.LoanBalance, MonthlyPayment = loan.MonthlyPayment,
            InterestRate = loan.InterestRate, PaymentDay = loan.PaymentDay,
            PaymentAccountId = loan.PaymentAccountId,
            OriginalAmount = loan.OriginalAmount, StartDate = loan.StartDate,
            FirstPaymentDate = loan.FirstPaymentDate, MaturityDate = loan.MaturityDate,
            AccruedInterest = loan.AccruedInterest, BalanceAsOfDate = loan.BalanceAsOfDate,
            InterestMethod = loan.InterestMethod
        },
        SavingsAccount sav => new SavingsAccount
        {
            Id = sav.Id, Name = sav.Name, Balance = sav.Balance, Description = sav.Description,
            IsActive = sav.IsActive, CreatedDate = sav.CreatedDate, UpdatedDate = sav.UpdatedDate,
            BudgetPlanId = sav.BudgetPlanId,
            Apy = sav.Apy, InterestPostingDay = sav.InterestPostingDay
        },
        CheckingAccount chk => new CheckingAccount
        {
            Id = chk.Id, Name = chk.Name, Balance = chk.Balance, Description = chk.Description,
            IsActive = chk.IsActive, CreatedDate = chk.CreatedDate, UpdatedDate = chk.UpdatedDate,
            BudgetPlanId = chk.BudgetPlanId,
            Apy = chk.Apy, InterestPostingDay = chk.InterestPostingDay
        },
        _ => throw new NotSupportedException($"Unknown Account subclass: {src.GetType().Name}")
    };
}
