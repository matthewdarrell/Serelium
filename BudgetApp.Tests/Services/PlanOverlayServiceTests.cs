using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using Xunit;

namespace BudgetApp.Tests.Services;

/// <summary>
/// Unit tests for the in-memory overlay merge logic. No DB involved — pure data transformation.
/// Verifies inheritance (no override → use real), override application (only listed fields apply),
/// null-override semantics (clearing nullable fields), tombstone (drop entity), and plan-only addition.
/// </summary>
public class PlanOverlayServiceTests
{
    private readonly PlanOverlayService _service = new();

    // ---- OverriddenFields CSV helpers ----

    [Fact]
    public void ParseOverriddenFields_EmptyOrNull_ReturnsEmptySet()
    {
        Assert.Empty(PlanOverlayService.ParseOverriddenFields(null));
        Assert.Empty(PlanOverlayService.ParseOverriddenFields(""));
        Assert.Empty(PlanOverlayService.ParseOverriddenFields("   "));
    }

    [Fact]
    public void ParseOverriddenFields_CaseInsensitive()
    {
        var set = PlanOverlayService.ParseOverriddenFields("Amount,EndDate");
        Assert.Contains("amount", set);
        Assert.Contains("ENDDATE", set);
    }

    [Fact]
    public void SerializeOverriddenFields_DedupesCaseInsensitive()
    {
        var csv = PlanOverlayService.SerializeOverriddenFields(new[] { "Amount", "amount", "EndDate" });
        var parts = csv.Split(',');
        Assert.Equal(2, parts.Length);
    }

    // ---- Expense merge ----

    [Fact]
    public void MergeExpenses_NoOverrides_PassesThroughRealEntities()
    {
        var real = new Expense { Id = 1, Name = "Netflix", Amount = 10m };
        var result = _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), Array.Empty<ExpenseOverride>());
        Assert.Single(result);
        Assert.Equal("Netflix", result[0].Name);
        Assert.Equal(10m, result[0].Amount);
    }

    [Fact]
    public void MergeExpenses_TombstoneOverride_HidesRealEntity()
    {
        var real = new Expense { Id = 1, Name = "Netflix", Amount = 10m };
        var ov = new ExpenseOverride { ExpenseId = 1, BudgetPlanId = 99, IsTombstone = true };
        var result = _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov });
        Assert.Empty(result);
    }

    [Fact]
    public void MergeExpenses_OverridesAmountAndEndDate_AppliedOnTopOfReal()
    {
        var real = new Expense { Id = 1, Name = "Netflix", Amount = 10m, EndDate = null, CategoryId = 5 };
        var ov = new ExpenseOverride
        {
            ExpenseId = 1,
            BudgetPlanId = 99,
            Amount = 15m,
            EndDate = new DateTime(2026, 12, 31),
            OverriddenFields = "Amount,EndDate"
        };

        var merged = _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov })[0];

        Assert.Equal(15m, merged.Amount);                       // overridden
        Assert.Equal(new DateTime(2026, 12, 31), merged.EndDate); // overridden (set)
        Assert.Equal("Netflix", merged.Name);                    // inherited
        Assert.Equal(5, merged.CategoryId);                      // inherited
    }

    [Fact]
    public void MergeExpenses_OverrideFieldNotInCsv_FieldIgnoredEvenIfColumnSet()
    {
        // Defensive: if override.Amount is non-null but "Amount" isn't in CSV, it must be ignored.
        var real = new Expense { Id = 1, Amount = 10m };
        var ov = new ExpenseOverride { ExpenseId = 1, BudgetPlanId = 99, Amount = 999m, OverriddenFields = "" };

        var merged = _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov })[0];
        Assert.Equal(10m, merged.Amount);
    }

    [Fact]
    public void MergeExpenses_OverrideClearsNullableEndDate_NullAppliesWhenInCsv()
    {
        var real = new Expense { Id = 1, EndDate = new DateTime(2026, 12, 31) };
        var ov = new ExpenseOverride { ExpenseId = 1, BudgetPlanId = 99, EndDate = null, OverriddenFields = "EndDate" };

        var merged = _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov })[0];
        Assert.Null(merged.EndDate);
    }

    [Fact]
    public void MergeExpenses_PlanOnlyExpense_IncludedInResult()
    {
        var planOnly = new Expense { Id = 100, Name = "Holiday Trip", Amount = 500m, BudgetPlanId = 99 };
        var result = _service.MergeExpenses(Array.Empty<Expense>(), new[] { planOnly }, Array.Empty<ExpenseOverride>());
        Assert.Single(result);
        Assert.Equal("Holiday Trip", result[0].Name);
    }

    [Fact]
    public void MergeExpenses_MergeDoesNotMutateInputRealEntity()
    {
        var real = new Expense { Id = 1, Name = "Netflix", Amount = 10m };
        var ov = new ExpenseOverride { ExpenseId = 1, BudgetPlanId = 99, Amount = 15m, OverriddenFields = "Amount" };

        _service.MergeExpenses(new[] { real }, Array.Empty<Expense>(), new[] { ov });

        Assert.Equal(10m, real.Amount); // real input untouched
    }

    // ---- Income merge ----

    [Fact]
    public void MergeIncomes_OverrideAmount_AppliedOnTopOfReal()
    {
        var real = new Income { Id = 1, Name = "Salary", Amount = 5000m, CategoryId = 3 };
        var ov = new IncomeOverride { IncomeId = 1, BudgetPlanId = 99, Amount = 5500m, OverriddenFields = "Amount" };

        var merged = _service.MergeIncomes(new[] { real }, Array.Empty<Income>(), new[] { ov })[0];
        Assert.Equal(5500m, merged.Amount);
        Assert.Equal("Salary", merged.Name);
        Assert.Equal(3, merged.CategoryId);
    }

    [Fact]
    public void MergeIncomes_TombstoneOverride_HidesRealIncome()
    {
        var real = new Income { Id = 1, Name = "Salary" };
        var ov = new IncomeOverride { IncomeId = 1, BudgetPlanId = 99, IsTombstone = true };
        var result = _service.MergeIncomes(new[] { real }, Array.Empty<Income>(), new[] { ov });
        Assert.Empty(result);
    }

    // ---- Transfer merge ----

    [Fact]
    public void MergeTransfers_OverrideUseDynamicAmount_AppliedOnTopOfReal()
    {
        var real = new Transfer { Id = 1, Name = "CC Payment", UseDynamicAmount = true, DynamicAmountType = "StatementBalance", Amount = 0m };
        var ov = new TransferOverride
        {
            TransferId = 1,
            BudgetPlanId = 99,
            UseDynamicAmount = false,
            Amount = 200m,
            OverriddenFields = "UseDynamicAmount,Amount"
        };

        var merged = _service.MergeTransfers(new[] { real }, Array.Empty<Transfer>(), new[] { ov })[0];
        Assert.False(merged.UseDynamicAmount);
        Assert.Equal(200m, merged.Amount);
        Assert.Equal("StatementBalance", merged.DynamicAmountType); // inherited
    }

    [Fact]
    public void MergeTransfers_OverrideClearsDynamicAmountType_NullAppliesWhenInCsv()
    {
        var real = new Transfer { Id = 1, DynamicAmountType = "StatementBalance" };
        var ov = new TransferOverride { TransferId = 1, BudgetPlanId = 99, DynamicAmountType = null, OverriddenFields = "DynamicAmountType" };

        var merged = _service.MergeTransfers(new[] { real }, Array.Empty<Transfer>(), new[] { ov })[0];
        Assert.Null(merged.DynamicAmountType);
    }

    // ---- Account merge (TPT) ----

    [Fact]
    public void MergeAccounts_CreditCard_OverrideCreditLimitAndBalance()
    {
        var real = new CreditCardAccount
        {
            Id = 1, Name = "Visa", CreditLimit = 5000m, CurrentBalance = 1000m, StatementBalance = 1000m
        };
        var ov = new AccountOverride
        {
            AccountId = 1,
            BudgetPlanId = 99,
            CreditLimit = 10000m,
            CurrentBalance = 0m,
            OverriddenFields = "CreditLimit,CurrentBalance"
        };

        var merged = (CreditCardAccount)_service.MergeAccounts(new[] { (Account)real }, Array.Empty<Account>(), new[] { ov })[0];
        Assert.Equal(10000m, merged.CreditLimit);
        Assert.Equal(0m, merged.CurrentBalance);
        Assert.Equal(1000m, merged.StatementBalance); // inherited
        Assert.Equal("Visa", merged.Name); // inherited from base
    }

    [Fact]
    public void MergeAccounts_LoanAccount_OverrideInterestRate()
    {
        var real = new LoanAccount { Id = 1, Name = "Mortgage", LoanBalance = 200000m, InterestRate = 6.5m, PaymentDay = 1 };
        var ov = new AccountOverride
        {
            AccountId = 1,
            BudgetPlanId = 99,
            InterestRate = 4.0m,
            OverriddenFields = "InterestRate"
        };

        var merged = (LoanAccount)_service.MergeAccounts(new[] { (Account)real }, Array.Empty<Account>(), new[] { ov })[0];
        Assert.Equal(4.0m, merged.InterestRate);
        Assert.Equal(200000m, merged.LoanBalance); // inherited
    }

    [Fact]
    public void MergeAccounts_CheckingAccount_OverrideBaseFieldOnly()
    {
        var real = new CheckingAccount { Id = 1, Name = "Chase", Balance = 1500m };
        var ov = new AccountOverride
        {
            AccountId = 1,
            BudgetPlanId = 99,
            Balance = 3000m,
            OverriddenFields = "Balance"
        };

        var merged = _service.MergeAccounts(new[] { (Account)real }, Array.Empty<Account>(), new[] { ov })[0];
        Assert.IsType<CheckingAccount>(merged);
        Assert.Equal(3000m, merged.Balance);
        Assert.Equal("Chase", merged.Name);
    }

    [Fact]
    public void MergeAccounts_OverrideSubclassFieldOnDifferentSubclass_Ignored()
    {
        // Defensive: an AccountOverride with CreditLimit set won't accidentally apply to a CheckingAccount.
        var real = new CheckingAccount { Id = 1, Name = "Chase", Balance = 1500m };
        var ov = new AccountOverride
        {
            AccountId = 1,
            BudgetPlanId = 99,
            CreditLimit = 9999m,
            OverriddenFields = "CreditLimit"
        };

        var merged = _service.MergeAccounts(new[] { (Account)real }, Array.Empty<Account>(), new[] { ov })[0];
        Assert.IsType<CheckingAccount>(merged);
        Assert.Equal(1500m, merged.Balance); // untouched
    }

    [Fact]
    public void MergeAccounts_TombstoneHidesAccount()
    {
        var real = new CheckingAccount { Id = 1, Name = "Old Checking" };
        var ov = new AccountOverride { AccountId = 1, BudgetPlanId = 99, IsTombstone = true };
        var result = _service.MergeAccounts(new[] { (Account)real }, Array.Empty<Account>(), new[] { ov });
        Assert.Empty(result);
    }

    [Fact]
    public void MergeAccounts_PlanOnlyAccount_IncludedInResult()
    {
        var planOnly = new SavingsAccount { Id = 100, Name = "Vacation Fund", Balance = 0m, BudgetPlanId = 99 };
        var result = _service.MergeAccounts(Array.Empty<Account>(), new[] { (Account)planOnly }, Array.Empty<AccountOverride>());
        Assert.Single(result);
        Assert.Equal("Vacation Fund", result[0].Name);
    }

    // ---- RecurringItemException merge (skip/lock inheritance) ----

    [Fact]
    public void MergeExceptions_DistinctOccurrences_ReturnsUnion()
    {
        var realSkip = new RecurringItemException { Id = 1, ItemType = "Expense", ItemId = 5, SkipDate = new DateTime(2026, 7, 1), BudgetPlanId = null };
        var planSkip = new RecurringItemException { Id = 2, ItemType = "Expense", ItemId = 5, SkipDate = new DateTime(2026, 8, 1), BudgetPlanId = 99 };

        var result = _service.MergeExceptions(new[] { realSkip }, new[] { planSkip });

        Assert.Equal(2, result.Count);
        Assert.Contains(result, e => e.Id == 1);
        Assert.Contains(result, e => e.Id == 2);
    }

    [Fact]
    public void MergeExceptions_SameOccurrence_RealWinsAndPlanRowDropped()
    {
        // Real budget skips this occurrence; plan has a (would-be) lock on the same occurrence key.
        var realSkip = new RecurringItemException { Id = 1, ItemType = "Transfer", ItemId = 7, SkipDate = new DateTime(2026, 7, 15), AccountId = 3, AmountOverride = null, BudgetPlanId = null };
        var planLock = new RecurringItemException { Id = 2, ItemType = "Transfer", ItemId = 7, SkipDate = new DateTime(2026, 7, 15), AccountId = 3, AmountOverride = 950m, BudgetPlanId = 99 };

        var result = _service.MergeExceptions(new[] { realSkip }, new[] { planLock });

        var single = Assert.Single(result);
        Assert.Equal(1, single.Id);          // the real row
        Assert.Null(single.AmountOverride);  // real skip, not the plan lock
    }

    [Fact]
    public void MergeExceptions_DiffersByAccountSide_KeepsBoth()
    {
        // Same transfer/date, different sides → distinct occurrence keys, both kept.
        var realFromSide = new RecurringItemException { Id = 1, ItemType = "Transfer", ItemId = 7, SkipDate = new DateTime(2026, 7, 15), AccountId = 3, BudgetPlanId = null };
        var planToSide = new RecurringItemException { Id = 2, ItemType = "Transfer", ItemId = 7, SkipDate = new DateTime(2026, 7, 15), AccountId = 4, AmountOverride = 100m, BudgetPlanId = 99 };

        var result = _service.MergeExceptions(new[] { realFromSide }, new[] { planToSide });

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void MergeExceptions_KeyMatchesOnDateOnly_IgnoringTimeComponent()
    {
        var realSkip = new RecurringItemException { Id = 1, ItemType = "Income", ItemId = 2, SkipDate = new DateTime(2026, 7, 1, 9, 30, 0), BudgetPlanId = null };
        var planSkip = new RecurringItemException { Id = 2, ItemType = "Income", ItemId = 2, SkipDate = new DateTime(2026, 7, 1, 0, 0, 0), BudgetPlanId = 99 };

        var result = _service.MergeExceptions(new[] { realSkip }, new[] { planSkip });

        var single = Assert.Single(result);
        Assert.Equal(1, single.Id); // real wins; same calendar date
    }
}
