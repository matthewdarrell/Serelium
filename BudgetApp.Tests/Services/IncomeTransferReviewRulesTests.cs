using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;

namespace BudgetApp.Tests.Services;

public class IncomeTransferReviewRulesTests
{
    [Fact]
    public void IncomeInflow_ExcludesRefundsTransfersCardPaymentsAndPairedLegs()
    {
        var payroll = Txn(2500m, "PAYROLL ACME", "Acme", 1, "INCOME", "INCOME_SALARY", 1);
        var refund = Txn(18m, "TARGET REFUND", "Target", 1, "GENERAL_MERCHANDISE", null, 2);
        var transferIn = Txn(400m, "TRANSFER FROM CHECKING", null, 2, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 3);
        var cardPayment = Txn(180m, "PAYMENT THANK YOU", null, 9, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", 4);
        var loan = Txn(50m, "LOAN CREDIT", null, 1, "LOAN_PAYMENTS", "LOAN_PAYMENTS_OTHER", 5);

        Assert.True(IncomeTransferReviewRules.IsIncomeInflow(payroll, false, false));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(refund, false, false));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(transferIn, false, false));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(cardPayment, true, false));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(loan, false, false));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(payroll, false, true));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(Txn(-20m, "SAFEWAY", "Safeway", 1, "FOOD", null, 6), false, false));
    }

    [Fact]
    public void PairOppositeLegs_DedupesSameAmountMovesAcrossLinkedAccounts()
    {
        var rows = new[]
        {
            Txn(-500m, "TRANSFER TO SAVINGS", null, 1, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER", 1, new DateOnly(2026, 11, 1)),
            Txn(500m, "TRANSFER FROM CHECKING", null, 2, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 2, new DateOnly(2026, 11, 2)),
            Txn(-500m, "TRANSFER TO SAVINGS", null, 1, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER", 3, new DateOnly(2026, 12, 1)),
            Txn(500m, "TRANSFER FROM CHECKING", null, 2, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 4, new DateOnly(2026, 12, 1)),
            Txn(-42m, "SAFEWAY", "Safeway", 1, "FOOD_AND_DRINK", null, 5, new DateOnly(2026, 12, 3))
        };

        var legs = IncomeTransferReviewRules.BuildTransferLegs(rows, new HashSet<int>());
        Assert.Equal(2, legs.Count);
        Assert.All(legs, leg =>
        {
            Assert.Equal(1, leg.FromAccountId);
            Assert.Equal(2, leg.ToAccountId);
            Assert.Equal(500m, leg.Amount);
            Assert.NotNull(leg.Inflow);
        });
        Assert.Equal(4, IncomeTransferReviewRules.PairedTransactionIds(legs).Count);
    }

    [Fact]
    public void UnpairedCardAutopay_StaysASingleTransferLeg()
    {
        var rows = new[]
        {
            Txn(-180m, "CHASE CREDIT CRD AUTOPAY", null, 1, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", 1, new DateOnly(2026, 11, 5)),
            Txn(-180m, "CHASE CREDIT CRD AUTOPAY", null, 1, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", 2, new DateOnly(2026, 12, 5))
        };
        var legs = IncomeTransferReviewRules.BuildTransferLegs(rows, new HashSet<int>());
        Assert.Equal(2, legs.Count);
        Assert.All(legs, leg =>
        {
            Assert.Equal(1, leg.FromAccountId);
            Assert.Null(leg.ToAccountId);
            Assert.Null(leg.Inflow);
        });
    }

    [Fact]
    public void CoversIncome_MatchesNameOrDepositAccountAndAmount()
    {
        var today = new DateOnly(2026, 12, 21);
        var salary = new Income
        {
            Name = "Acme Salary",
            Amount = 2500m,
            DepositAccountId = 1,
            IsActive = true,
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Frequency = "Monthly"
        };
        var payroll = Txn(2500m, "PAYROLL ACME SALARY", "Acme", 1, "INCOME", "INCOME_SALARY", 1);
        var other = Txn(40m, "VENMO FROM PAT", "Venmo", 1, "TRANSFER_IN", null, 2);
        Assert.True(IncomeTransferReviewRules.CoversIncome(salary, payroll, today));
        Assert.False(IncomeTransferReviewRules.CoversIncome(salary, other, today));

        var unrelated = new Income
        {
            Name = "Missing Pay",
            Amount = 900m,
            DepositAccountId = 1,
            IsActive = true,
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Frequency = "Monthly"
        };
        Assert.False(IncomeTransferReviewRules.CoversIncome(unrelated, payroll, today));
    }

    [Fact]
    public void CoversTransfer_MatchesAccountsAndAmount()
    {
        var today = new DateOnly(2026, 12, 21);
        var transfer = new Transfer
        {
            Name = "Savings sweep",
            Amount = 500m,
            FromAccountId = 1,
            ToAccountId = 2,
            IsActive = true,
            Frequency = "Monthly",
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var outflow = Txn(-500m, "ONLINE TRANSFER", null, 1, "TRANSFER_OUT", null, 1);
        var inflow = Txn(500m, "ONLINE TRANSFER", null, 2, "TRANSFER_IN", null, 2);
        var legs = IncomeTransferReviewRules.BuildTransferLegs([outflow, inflow], new HashSet<int>());
        Assert.True(IncomeTransferReviewRules.CoversTransfer(transfer, Assert.Single(legs), today));
    }

    [Fact]
    public void IncomeCadence_AllowsTwoIncomeCategoryDeposits()
    {
        var cadence = IncomeTransferReviewRules.DetectIncomeCadence(
        [
            new DateOnly(2026, 10, 3),
            new DateOnly(2026, 11, 2)
        ], incomeCategory: true);
        Assert.NotNull(cadence);

        Assert.NotNull(IncomeTransferReviewRules.DetectIncomeCadence(
        [
            new DateOnly(2026, 10, 3),
            new DateOnly(2026, 11, 2)
        ], incomeCategory: false));
        Assert.Null(IncomeTransferReviewRules.DetectIncomeCadence(
        [
            new DateOnly(2026, 10, 3)
        ], incomeCategory: true));
    }

    [Fact]
    public void Pairing_DoesNotMatchOppositeRetailCardPurchaseAndRefund()
    {
        var cards = new HashSet<int> { 8, 9 };
        var legs = IncomeTransferReviewRules.BuildTransferLegs(
        [
            Txn(-42.18m, "HARMONS GROCERY", "Harmons", 8, "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES", 1, new DateOnly(2026, 12, 1)),
            Txn(42.18m, "AMAZON REFUND", "Amazon", 9, "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_ONLINE_MARKETPLACES", 2, new DateOnly(2026, 12, 2)),
            Txn(-18.40m, "TESLA SUPERCHARGER", "Tesla", 9, "TRANSPORTATION", "TRANSPORTATION_GAS", 3, new DateOnly(2026, 12, 4)),
            Txn(18.40m, "STATEMENT CREDIT", null, 8, "GENERAL_MERCHANDISE", null, 4, new DateOnly(2026, 12, 5))
        ], cards);

        Assert.DoesNotContain(legs, leg => leg.Inflow != null);
        Assert.False(IncomeTransferReviewRules.CanPairAsTransfer(
            Txn(-42.18m, "HARMONS GROCERY", "Harmons", 8, "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES", 1),
            Txn(42.18m, "AMAZON REFUND", "Amazon", 9, "GENERAL_MERCHANDISE", null, 2),
            cards));
    }

    [Fact]
    public void Pairing_CardMedicalPurchaseAndCheckingHsaReimbursement_StayUnpaired()
    {
        var cards = new HashSet<int> { 9 };
        var medical = Txn(-549m, "NATIVE MEDICINE", "Native Medicine", 9, "MEDICAL", "MEDICAL_PRIMARY_CARE", 1, new DateOnly(2026, 12, 1));
        var hsa = Txn(549m, "HSA REIMBURSEMENT", null, 1, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 2, new DateOnly(2026, 12, 3));

        Assert.False(IncomeTransferReviewRules.CanPairAsTransfer(medical, hsa, cards));
        var legs = IncomeTransferReviewRules.BuildTransferLegs([medical, hsa], cards);
        Assert.DoesNotContain(legs, leg => leg.Inflow != null);
        Assert.DoesNotContain(legs, leg => leg.Outflow.Id == medical.Id);

        foreach (var (primary, detailed) in new[]
        {
            ("FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            ("GENERAL_MERCHANDISE", null),
            ("GENERAL_SERVICES", "GENERAL_SERVICES_INSURANCE"),
            ("ENTERTAINMENT", null),
            ("TRAVEL", "TRAVEL_FLIGHTS"),
            ("TRANSPORTATION", "TRANSPORTATION_GAS"),
            ("PERSONAL_CARE", null),
            ("RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            ("HOME_IMPROVEMENT", "HOME_IMPROVEMENT_HARDWARE")
        })
        {
            var purchase = Txn(-549m, "AUTOPAY PAYMENT", "Merchant", 9, primary, detailed, 3);
            Assert.False(IncomeTransferReviewRules.CanPairAsTransfer(purchase, hsa, cards));
        }
    }

    [Fact]
    public void Pairing_CheckingPaymentOntoCard_StillPairs()
    {
        var cards = new HashSet<int> { 9 };
        var payment = Txn(-549m, "RH GOLD AUTOPAY", null, 1, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", 1, new DateOnly(2026, 12, 1));
        var credit = Txn(549m, "PAYMENT THANK YOU", null, 9, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT", 2, new DateOnly(2026, 12, 2));
        var cardCashAdvance = Txn(-300m, "CASH ADVANCE TRANSFER", null, 9, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER", 3, new DateOnly(2026, 12, 4));
        var checkingIn = Txn(300m, "TRANSFER FROM RH GOLD", null, 1, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 4, new DateOnly(2026, 12, 4));

        var legs = IncomeTransferReviewRules.BuildTransferLegs([payment, credit, cardCashAdvance, checkingIn], cards);
        Assert.Contains(legs, leg => leg.FromAccountId == 1 && leg.ToAccountId == 9 && leg.Inflow != null);
        Assert.Contains(legs, leg => leg.FromAccountId == 9 && leg.ToAccountId == 1 && leg.Inflow != null);
    }

    [Fact]
    public void TransferKeywords_DoNotMatchNachoDaddyOrWireless()
    {
        var nacho = Txn(-28.40m, "Nacho Daddy", "Nacho Daddy", 9, "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", 1);
        var wireless = Txn(-85.00m, "Wireless", "Wireless", 1, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_TELEPHONE", 2);
        var ach = Txn(-200m, "ACH TRANSFER TO SAVINGS", null, 1, null, null, 3);
        var wire = Txn(-150m, "WIRE OUT", null, 1, null, null, 4);

        Assert.False(IncomeTransferReviewRules.HasTransferSignal(nacho, postedOnCreditCard: true));
        Assert.False(IncomeTransferReviewRules.IsTransferLike(nacho, postedOnCreditCard: true));
        Assert.False(IncomeTransferReviewRules.HasKeywordTransferSignal(nacho));
        Assert.False(IncomeTransferReviewRules.HasTransferSignal(wireless, postedOnCreditCard: false));
        Assert.False(IncomeTransferReviewRules.IsTransferLike(wireless, postedOnCreditCard: false));
        Assert.False(IncomeTransferReviewRules.HasKeywordTransferSignal(wireless));

        Assert.True(IncomeTransferReviewRules.HasKeywordTransferSignal(ach));
        Assert.True(IncomeTransferReviewRules.IsTransferLike(ach, postedOnCreditCard: false));
        Assert.True(IncomeTransferReviewRules.HasKeywordTransferSignal(wire));
        Assert.True(IncomeTransferReviewRules.IsTransferLike(wire, postedOnCreditCard: false));

        var restaurantKeyword = Txn(-18m, "VENMO CAFE", "Venmo Cafe", 9, "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", 5);
        Assert.True(IncomeTransferReviewRules.HasKeywordTransferSignal(restaurantKeyword));
        Assert.False(IncomeTransferReviewRules.IsTransferLike(restaurantKeyword, postedOnCreditCard: true));

        var legs = IncomeTransferReviewRules.BuildTransferLegs(
        [
            nacho,
            Txn(-31.10m, "Nacho Daddy", "Nacho Daddy", 9, "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", 6, new DateOnly(2026, 12, 8)),
            wireless,
            Txn(-85.00m, "Wireless", "Wireless", 1, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_TELEPHONE", 7, new DateOnly(2026, 12, 15))
        ], new HashSet<int> { 9 });
        Assert.Empty(legs);
    }

    [Fact]
    public void TransferAmounts_RejectTwoWildlyDifferentVenmoDeposits()
    {
        Assert.False(IncomeTransferReviewRules.TransferAmountsAreConsistent([300.55m, 940.00m]));
        Assert.True(IncomeTransferReviewRules.TransferAmountsAreConsistent([500m, 500m]));
        Assert.True(IncomeTransferReviewRules.TransferAmountsAreConsistent([500m, 510m, 495m]));
    }

    [Fact]
    public void BudgetedIncome_MatchesDisneyCreditKeywordAndNearAmountReimbursement()
    {
        var today = new DateOnly(2026, 12, 21);
        var hulu = new Income
        {
            Name = "Hulu Disney Bundle Refund",
            Amount = 10m,
            IsActive = true,
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Frequency = "Monthly"
        };
        var credit = Txn(10m, "$120 Disney Streaming Credit", null, 9, "ENTERTAINMENT", null, 1);
        Assert.True(IncomeTransferReviewRules.HasNameSignalForBudgetedIncome(hulu, credit, today));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(credit, true, false));

        var gma = new Income
        {
            Name = "GMA Nursing Center",
            Amount = 544m,
            DepositAccountId = 1,
            IsActive = true,
            StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Frequency = "Monthly"
        };
        var first = Txn(549m, "HSA REIMBURSEMENT", null, 1, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 2, new DateOnly(2026, 10, 15));
        var second = Txn(549m, "HSA REIMBURSEMENT", null, 1, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER", 3, new DateOnly(2026, 11, 14));
        Assert.True(IncomeTransferReviewRules.AmountNearBudgetedIncome(544m, 549m));
        Assert.True(IncomeTransferReviewRules.RepeatingAmountSupportsIncome(gma, [first, second]));
        Assert.False(IncomeTransferReviewRules.RepeatingAmountSupportsIncome(gma, [first]));
        Assert.False(IncomeTransferReviewRules.IsIncomeInflow(first, false, false));
    }

    [Fact]
    public void Pairing_RequiresDifferentAccountsAndACloseDate()
    {
        Assert.True(IncomeTransferReviewRules.AmountsPair(-200m, 200m));
        Assert.False(IncomeTransferReviewRules.AmountsPair(-200m, 80m));

        var sameAccount = IncomeTransferReviewRules.BuildTransferLegs(
        [
            Txn(-200m, "TRANSFER OUT", null, 1, "TRANSFER_OUT", null, 1, new DateOnly(2026, 12, 1)),
            Txn(200m, "TRANSFER IN", null, 1, "TRANSFER_IN", null, 2, new DateOnly(2026, 12, 1))
        ], new HashSet<int>());
        Assert.Equal(2, sameAccount.Count);
        Assert.All(sameAccount, leg => Assert.Null(leg.Inflow));

        var farApart = IncomeTransferReviewRules.BuildTransferLegs(
        [
            Txn(-200m, "TRANSFER OUT", null, 1, "TRANSFER_OUT", null, 1, new DateOnly(2026, 11, 1)),
            Txn(200m, "TRANSFER IN", null, 2, "TRANSFER_IN", null, 2, new DateOnly(2026, 11, 10))
        ], new HashSet<int>());
        Assert.Equal(2, farApart.Count);
    }

    [Fact]
    public void ExpectedInWindow_HonorsFrequencyAndEndDate()
    {
        var start = new DateOnly(2026, 9, 22);
        var end = new DateOnly(2026, 12, 21);
        Assert.True(SpendReviewRules.ExpectedInWindow(
            new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), null, "Monthly", null, start, end));
        Assert.False(SpendReviewRules.ExpectedInWindow(
            new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            "Monthly", null, start, end));
        Assert.False(SpendReviewRules.ExpectedInWindow(
            new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc), null, "Yearly", null, start, end));
    }

    private static BankTransaction Txn(
        decimal amount,
        string name,
        string? merchant,
        int accountId,
        string? category,
        string? detailed,
        int id,
        DateOnly? date = null) => new()
    {
        Id = id,
        Amount = amount,
        Name = name,
        MerchantName = merchant,
        AccountId = accountId,
        CategoryPrimary = category,
        CategoryDetailed = detailed,
        PostedDate = date ?? new DateOnly(2026, 12, 1)
    };
}
