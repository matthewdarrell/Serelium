using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Tests.Services;

public class SpendReviewRulesTests
{
    [Fact]
    public void IncomeRefundsTransfersAndCardPayments_AreExcluded()
    {
        Assert.True(SpendReviewRules.IsIncomeRefundOrCredit(2500m, "INCOME", "INCOME_SALARY", "PAYROLL", null));
        Assert.True(SpendReviewRules.IsIncomeRefundOrCredit(18m, "GENERAL_MERCHANDISE", null, "REFUND TARGET", "Target"));
        Assert.True(SpendReviewRules.IsInternalTransfer("TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER", "TRANSFER TO SAVINGS", null));
        Assert.True(SpendReviewRules.IsCreditCardPayment(-400m, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", "CHASE CREDIT CRD AUTOPAY", null, false));
        Assert.True(SpendReviewRules.IsCreditCardPayment(400m, null, null, "PAYMENT THANK YOU", null, true));

        Assert.False(SpendReviewRules.IsIncomeRefundOrCredit(-15.99m, "ENTERTAINMENT", null, "NETFLIX", "Netflix"));
        Assert.False(SpendReviewRules.IsInternalTransfer("FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES", "WHOLE FOODS", "Whole Foods"));
        Assert.False(SpendReviewRules.IsCreditCardPayment(-42m, "GENERAL_MERCHANDISE", null, "TARGET", "Target", false));
    }

    [Fact]
    public void PendingAndExcludedRows_AreDroppedFromTheReviewSet()
    {
        var pending = Txn(-12m, "NETFLIX", pending: true);
        var outflow = Txn(-12m, "NETFLIX");
        Assert.True(SpendReviewRules.IsExcludedOutflow(pending, false));
        Assert.False(SpendReviewRules.IsExcludedOutflow(outflow, false));
    }

    [Fact]
    public void Cadence_DetectsMonthlyAndWeekly_AndRejectsSparseNoise()
    {
        var monthly = SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 9, 12),
            new DateOnly(2026, 10, 12),
            new DateOnly(2026, 11, 11)
        ]);
        Assert.NotNull(monthly);
        Assert.Equal("Monthly", monthly!.Frequency);

        var weekly = SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 8),
            new DateOnly(2026, 11, 15),
            new DateOnly(2026, 11, 22)
        ]);
        Assert.Equal("Weekly", weekly!.Frequency);

        Assert.Null(SpendReviewRules.DetectCadence([new DateOnly(2026, 11, 1)]));
        Assert.Null(SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 9, 4)
        ]));
    }

    [Fact]
    public void CategoryThreshold_UsesMonthlyEquivalentOverTheLookback()
    {
        var monthly = SpendReviewRules.MonthlyEquivalent(360m, 90);
        Assert.True(monthly >= 100m);
        Assert.True(SpendReviewRules.MonthlyEquivalent(90m, 90) < 100m);
    }

    [Fact]
    public void Drift_RequiresBothPercentAndDollarFloors()
    {
        Assert.True(SpendReviewRules.IsMaterialDrift(100m, 150m, 15m, 15m));
        Assert.False(SpendReviewRules.IsMaterialDrift(100m, 110m, 15m, 15m));
        Assert.False(SpendReviewRules.IsMaterialDrift(20m, 28m, 15m, 15m));
        Assert.Equal(SpendReviewDirections.OverBudget, SpendReviewRules.DriftDirection(100m, 150m));
        Assert.Equal(SpendReviewDirections.UnderBudget, SpendReviewRules.DriftDirection(100m, 70m));
    }

    [Fact]
    public void Coverage_UsesNameOrAlias_AndEstimateRequiresAlias()
    {
        var netflix = new Expense { Name = "Netflix", AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };
        var groceries = new Expense { Name = "Groceries", AmountPolicy = AmountPolicies.Estimate, MatchAlias = "WHOLEFDS", IsActive = true };
        var charge = Txn(-15.99m, "NETFLIX.COM", merchant: "Netflix", accountId: 1);
        var food = Txn(-54m, "WHOLEFDS #123", merchant: "Whole Foods", accountId: 1);
        var other = Txn(-54m, "SAFEWAY", merchant: "Safeway", accountId: 1);

        Assert.True(SpendReviewRules.CoversExpense(netflix, charge));
        Assert.True(SpendReviewRules.CoversExpense(groceries, food));
        Assert.False(SpendReviewRules.CoversExpense(groceries, other));
    }

    [Fact]
    public void ExpiredSnooze_IsNotActive()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var permanent = new SpendReviewDismissal { SnoozeUntil = null };
        var live = new SpendReviewDismissal { SnoozeUntil = now.AddDays(3) };
        var expired = new SpendReviewDismissal { SnoozeUntil = now.AddDays(-1) };

        Assert.True(SpendReviewRules.IsDismissalActive(permanent, now));
        Assert.True(SpendReviewRules.IsDismissalActive(live, now));
        Assert.False(SpendReviewRules.IsDismissalActive(expired, now));
        Assert.True(SpendReviewRules.IsDismissalExpired(expired, now));
    }

    private static BankTransaction Txn(
        decimal amount,
        string name,
        string? merchant = null,
        int? accountId = 1,
        bool pending = false) => new()
    {
        Amount = amount,
        Name = name,
        MerchantName = merchant,
        AccountId = accountId,
        Pending = pending,
        PostedDate = new DateOnly(2026, 12, 1)
    };
}
