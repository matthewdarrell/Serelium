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
        Assert.False(SpendReviewRules.IsInternalTransfer("FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", "Nacho Daddy", "Nacho Daddy"));
        Assert.True(SpendReviewRules.IsInternalTransfer(null, null, "XFER TO SAVINGS", null));
        Assert.False(SpendReviewRules.IsInternalTransfer(null, null, "PREXFEREE", null));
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
    public void Cadence_RejectsTripBurstsAndTwoIrregularVisits()
    {
        Assert.Null(SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 11, 1),
            new DateOnly(2026, 11, 2),
            new DateOnly(2026, 11, 3)
        ]));

        Assert.Null(SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 10, 3),
            new DateOnly(2026, 11, 2)
        ]));

        Assert.Null(SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 11, 7),
            new DateOnly(2026, 11, 7),
            new DateOnly(2026, 11, 8),
            new DateOnly(2026, 11, 8),
            new DateOnly(2026, 11, 8),
            new DateOnly(2026, 12, 6),
            new DateOnly(2026, 12, 6),
            new DateOnly(2026, 12, 7)
        ]));
    }

    [Fact]
    public void Cadence_KeepsAGenuineMonthlySubscription()
    {
        var cadence = SpendReviewRules.DetectCadence(
        [
            new DateOnly(2026, 9, 18),
            new DateOnly(2026, 10, 18),
            new DateOnly(2026, 11, 18)
        ]);
        Assert.NotNull(cadence);
        Assert.Equal("Monthly", cadence!.Frequency);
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
    public void Coverage_UsesNameOrAlias_AndEstimateMatchesCategoryOrMerchant()
    {
        var netflix = new Expense { Name = "Netflix", Amount = 15.99m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };
        var groceries = new Expense { Name = "Groceries", AmountPolicy = AmountPolicies.Estimate, MatchAlias = "WHOLEFDS", IsActive = true };
        var restaurants = new Expense { Name = "Restaurants", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var target = new Expense { Name = "Target", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var charge = Txn(-15.99m, "NETFLIX.COM", merchant: "Netflix", accountId: 1);
        var food = Txn(-54m, "WHOLEFDS #123", merchant: "Whole Foods", accountId: 1);
        var other = Txn(-54m, "SAFEWAY", merchant: "Safeway", accountId: 1);
        var dinner = Txn(-42m, "CHIPOTLE 123", merchant: "Chipotle", accountId: 1, category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_RESTAURANT");
        var shop = Txn(-38m, "TARGET T-1234", merchant: "Target", accountId: 2);

        Assert.True(SpendReviewRules.CoversExpense(netflix, charge));
        Assert.True(SpendReviewRules.CoversExpense(groceries, food));
        Assert.False(SpendReviewRules.CoversExpense(groceries, other));
        Assert.True(SpendReviewRules.CoversExpense(restaurants, dinner));
        Assert.True(SpendReviewRules.CoversExpense(target, shop));
        Assert.False(SpendReviewRules.CoversExpense(netflix, Txn(-8.50m, "TESLA SUPERCHARGER", merchant: "Tesla", accountId: 1)));
    }

    [Fact]
    public void Coverage_EstimateDoesNotTreatPartialNameTokensAsAHit()
    {
        var fastFood = new Expense { Name = "Fast Food", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var groceries = Txn(-54m, "WHOLE FOODS MARKET", merchant: "Whole Foods", accountId: 1,
            category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_GROCERIES");
        Assert.False(SpendReviewRules.CoversExpense(fastFood, groceries));
    }

    [Fact]
    public void CategoryCoverage_RequiresCategoryIdentityOrAMeaningfulShare()
    {
        var today = new DateOnly(2026, 12, 21);
        var restaurants = new Expense { Id = 1, Name = "Restaurants", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var grok = new Expense { Id = 2, Name = "X/Grok", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var geico = new Expense { Id = 3, Name = "Geico", AmountPolicy = AmountPolicies.Estimate, IsActive = true };
        var netflix = new Expense { Id = 4, Name = "Netflix", Amount = 15.99m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };

        var restaurantRows = new[]
        {
            Txn(-42m, "THE CHEESECAKE FACTORY", merchant: "Cheesecake Factory", category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_RESTAURANT", id: 1),
            Txn(-18m, "CHIPOTLE", merchant: "Chipotle", category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_RESTAURANT", id: 2),
            Txn(-16m, "XAI GROK", merchant: "X Grok", category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_RESTAURANT", id: 3)
        };
        Assert.True(SpendReviewRules.CoversCategory(restaurants, restaurantRows, "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", today));
        Assert.False(SpendReviewRules.CoversCategory(grok, restaurantRows, "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", today));

        var hairRows = new[]
        {
            Txn(-45m, "GREAT CLIPS", merchant: "Great Clips", category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 4),
            Txn(-140m, "GEICO AUTO", merchant: "Geico", category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 5)
        };
        Assert.False(SpendReviewRules.CoversCategory(geico, hairRows, "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY", today));

        var tv = new[]
        {
            Txn(-15.99m, "NETFLIX.COM", merchant: "Netflix", accountId: 1, category: "ENTERTAINMENT", detailed: "ENTERTAINMENT_TV_AND_MOVIES", id: 6)
        };
        Assert.True(SpendReviewRules.CoversCategory(netflix, tv, "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES", today));
    }

    [Fact]
    public void CategoryCoverage_UnaliasedFixedAmountAlone_DoesNotCoverUnrelatedCategory()
    {
        var today = new DateOnly(2026, 12, 21);
        var geico = new Expense { Id = 1, Name = "Geico", Amount = 132.95m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };
        var grok = new Expense { Id = 2, Name = "X/Grok", Amount = 16.00m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };
        var fee = new Expense { Id = 3, Name = "X1 Cardholder Fee", Amount = 3.50m, AmountPolicy = AmountPolicies.Unset, IsActive = true, PaymentAccountId = 1 };

        var hair = new[]
        {
            Txn(-132.95m, "FACE CARD", merchant: "Face Card", accountId: 1, category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 1),
            Txn(-128.00m, "FACE CARD SALON", merchant: "Face Card", accountId: 1, category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 2)
        };
        Assert.False(SpendReviewRules.CoversExpense(geico, hair[0], today));
        Assert.False(SpendReviewRules.CoversCategory(geico, hair, "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY", today));

        var loans = new[]
        {
            Txn(-16.00m, "STUDENT LOAN PAYMENT", merchant: "Student Loan", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", id: 3),
            Txn(-16.25m, "STUDENT LN PMT", merchant: "Student Loan", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", id: 4)
        };
        Assert.False(SpendReviewRules.CoversExpense(grok, loans[0], today));
        Assert.False(SpendReviewRules.CoversCategory(grok, loans, "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", today));

        var atm = new[]
        {
            Txn(-3.50m, "ATM FEE", merchant: "ATM", accountId: 1, category: "BANK_FEES", detailed: "BANK_FEES_ATM_FEES", id: 5),
            Txn(-3.00m, "ATM WITHDRAWAL FEE", merchant: "ATM", accountId: 1, category: "BANK_FEES", detailed: "BANK_FEES_ATM_FEES", id: 6)
        };
        Assert.False(SpendReviewRules.CoversCategory(fee, atm, "BANK_FEES", "BANK_FEES_ATM_FEES", today));
    }

    [Fact]
    public void CategoryCoverage_ModelYLeaseCoversCarLoanPayments_WithoutAmountOnlyFallback()
    {
        var today = new DateOnly(2026, 12, 21);
        var lease = new Expense
        {
            Id = 10,
            Name = "Model Y Lease",
            Amount = 643.82m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "Tesla Finance|Tesla",
            IsActive = true,
            PaymentAccountId = 1
        };
        var geico = new Expense { Id = 1, Name = "Geico", Amount = 132.95m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };
        var grok = new Expense { Id = 2, Name = "X/Grok", Amount = 16.00m, AmountPolicy = AmountPolicies.Fixed, IsActive = true, PaymentAccountId = 1 };

        var carLoans = new[]
        {
            Txn(-643.82m, "TESLA FINANCE", merchant: "Tesla Finance", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_CAR_PAYMENT", id: 1),
            Txn(-643.82m, "TESLA FINANCE", merchant: "Tesla Finance", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_CAR_PAYMENT", id: 2),
            Txn(-643.82m, "TESLA MOTORS MODEL Y", merchant: "Tesla", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_CAR_PAYMENT", id: 3)
        };
        Assert.True(SpendReviewRules.CoversCategoryCharge(lease, carLoans[0], today));
        Assert.True(SpendReviewRules.CoversCategory(lease, carLoans, "LOAN_PAYMENTS", "LOAN_PAYMENTS_CAR_PAYMENT", today));

        var automotive = new[]
        {
            Txn(-12.40m, "TESLA SUPERCHARGER", merchant: "Tesla", accountId: 1, category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_AUTOMOTIVE", id: 4),
            Txn(-18.10m, "TESLA SUPERCHARGER", merchant: "Tesla", accountId: 1, category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_AUTOMOTIVE", id: 5),
            Txn(-9.50m, "TESLA SUPERCHARGER", merchant: "Tesla", accountId: 1, category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_AUTOMOTIVE", id: 6)
        };
        Assert.False(SpendReviewRules.CoversCategoryCharge(lease, automotive[0], today));
        Assert.False(SpendReviewRules.CoversCategory(lease, automotive, "GENERAL_SERVICES", "GENERAL_SERVICES_AUTOMOTIVE", today));

        var hair = new[]
        {
            Txn(-132.95m, "FACE CARD", merchant: "Face Card", accountId: 1, category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 7),
            Txn(-128.00m, "FACE CARD SALON", merchant: "Face Card", accountId: 1, category: "PERSONAL_CARE", detailed: "PERSONAL_CARE_HAIR_AND_BEAUTY", id: 8)
        };
        Assert.False(SpendReviewRules.CoversCategory(geico, hair, "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY", today));

        var student = new[]
        {
            Txn(-16.00m, "STUDENT LOAN PAYMENT", merchant: "Student Loan", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", id: 9),
            Txn(-16.25m, "STUDENT LN PMT", merchant: "Student Loan", accountId: 1, category: "LOAN_PAYMENTS", detailed: "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", id: 10)
        };
        Assert.False(SpendReviewRules.CoversCategory(grok, student, "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT", today));
    }

    [Fact]
    public void Coverage_FixedBillIgnoresUnrelatedMicroChargesOnABroadAlias()
    {
        var fsd = new Expense
        {
            Name = "Full Self Driving",
            Amount = 105.68m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "Tesla",
            IsActive = true,
            PaymentAccountId = 1
        };
        var subscription = Txn(-105.68m, "TESLA FSD", merchant: "Tesla", accountId: 1);
        var charger = Txn(-12.40m, "TESLA SUPERCHARGER", merchant: "Tesla", accountId: 1);

        Assert.True(SpendReviewRules.CoversExpense(fsd, subscription));
        Assert.False(SpendReviewRules.CoversExpense(fsd, charger));
    }

    [Fact]
    public void Coverage_AllowsCrossAccountWhenAliasAndAmountMatch()
    {
        var rent = new Expense
        {
            Name = "Astra Tower",
            Amount = 4375m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "BILT CARD HOUSING",
            IsActive = true,
            PaymentAccountId = 1
        };
        var postedOnCard = Txn(-4375m, "BILT CARD HOUSING", merchant: "Bilt", accountId: 9);
        Assert.True(SpendReviewRules.CoversExpense(rent, postedOnCard));
    }

    [Fact]
    public void PassThroughLeg_SameBillOnAnotherAccountWithinThreeDays()
    {
        var rent = new Expense
        {
            Name = "Astra Tower",
            Amount = 4375m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "BILT CARD HOUSING",
            IsActive = true,
            PaymentAccountId = 1
        };
        var funded = Txn(-4375m, "BILT CARD HOUSING", accountId: 1, id: 1);
        var cardSide = Txn(-4375m, "BPS*BILT RENT", merchant: "Bilt Rent", accountId: 9,
            category: "RENT_AND_UTILITIES", detailed: "RENT_AND_UTILITIES_RENT", id: 2);
        Assert.False(SpendReviewRules.CoversExpense(rent, cardSide));
        Assert.True(SpendReviewRules.IsPassThroughLeg(cardSide, funded, rent));

        cardSide.PostedDate = funded.PostedDate.AddDays(3);
        Assert.True(SpendReviewRules.IsPassThroughLeg(cardSide, funded, rent));
        cardSide.PostedDate = funded.PostedDate.AddDays(4);
        Assert.False(SpendReviewRules.IsPassThroughLeg(cardSide, funded, rent));
        cardSide.PostedDate = funded.PostedDate;

        Assert.False(SpendReviewRules.IsPassThroughLeg(funded, funded, rent));
        Assert.False(SpendReviewRules.IsPassThroughLeg(
            Txn(-4375m, "BPS*BILT RENT", accountId: 1, id: 3), funded, rent));
        Assert.False(SpendReviewRules.IsPassThroughLeg(
            Txn(-150m, "STORAGE UNIT", accountId: 9, id: 4), funded, rent));
        Assert.False(SpendReviewRules.IsPassThroughLeg(
            Txn(4375m, "BILT REFUND", accountId: 9, id: 5), funded, rent));
        Assert.False(SpendReviewRules.IsPassThroughLeg(
            Txn(-4375m, "BPS*BILT RENT", accountId: null, id: 6), funded, rent));

        var drifted = Txn(-4100m, "BILT CARD HOUSING", accountId: 1, id: 7);
        Assert.False(SpendReviewRules.IsPassThroughLeg(
            Txn(-4100m, "BPS*BILT RENT", accountId: 9, id: 8), drifted, rent));

        rent.AmountPolicy = AmountPolicies.Estimate;
        Assert.False(SpendReviewRules.IsPassThroughLeg(cardSide, funded, rent));
    }

    [Fact]
    public void PassThroughLeg_RequiresSharedCategoryOrDistinctiveMerchantToken()
    {
        var rent = new Expense
        {
            Name = "Astra Tower",
            Amount = 4375m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "BILT CARD HOUSING",
            IsActive = true
        };
        var funded = Txn(-4375m, "BILT CARD HOUSING", accountId: 1, id: 1,
            category: "RENT_AND_UTILITIES", detailed: "RENT_AND_UTILITIES_RENT");

        var sameCategoryOnly = Txn(-4375m, "LANDLORD PORTAL", accountId: 9, id: 2,
            category: "RENT_AND_UTILITIES", detailed: "RENT_AND_UTILITIES_RENT");
        Assert.True(SpendReviewRules.IsPassThroughLeg(sameCategoryOnly, funded, rent));

        var sharedTokenOnly = Txn(-4375m, "Bilt Housing Payment", accountId: 9, id: 3,
            category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_OTHER_GENERAL_SERVICES");
        Assert.True(SpendReviewRules.IsPassThroughLeg(sharedTokenOnly, funded, rent));

        var neither = Txn(-4375m, "Dealership Deposit", accountId: 9, id: 4,
            category: "TRANSPORTATION", detailed: "TRANSPORTATION_OTHER");
        Assert.False(SpendReviewRules.IsPassThroughLeg(neither, funded, rent));

        var onlyGenericWords = Txn(-4375m, "Online Card Payment Purchase POS Store", accountId: 9, id: 5);
        var genericFunded = Txn(-4375m, "Debit Credit Payment Online", accountId: 1, id: 6);
        Assert.False(SpendReviewRules.IsPassThroughLeg(onlyGenericWords, genericFunded, rent));

        var uncategorizedA = Txn(-4375m, "Alpha", accountId: 9, id: 7);
        var uncategorizedB = Txn(-4375m, "Beta", accountId: 1, id: 8);
        Assert.False(SpendReviewRules.IsPassThroughLeg(uncategorizedA, uncategorizedB, rent));
    }

    [Fact]
    public void PassThroughLeg_UnrelatedSmallChargesWithinTwoPercent_DoNotPair()
    {
        var googleOne = new Expense
        {
            Name = "Google One",
            Amount = 2.12m,
            AmountPolicy = AmountPolicies.Fixed,
            IsActive = true
        };
        var googleCharge = Txn(-2.12m, "GOOGLE ONE", accountId: 1, id: 1,
            category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_OTHER_GENERAL_SERVICES");
        var costco = Txn(-2.16m, "COSTCO WHSE", merchant: "Costco", accountId: 9, id: 2,
            category: "GENERAL_MERCHANDISE", detailed: "GENERAL_MERCHANDISE_SUPERSTORES");
        Assert.False(SpendReviewRules.IsPassThroughLeg(costco, googleCharge, googleOne));

        var vpn = new Expense
        {
            Name = "ExpressVPN",
            Amount = 12.95m,
            AmountPolicy = AmountPolicies.Fixed,
            IsActive = true
        };
        var vpnCharge = Txn(-12.95m, "EXPRESSVPN", accountId: 1, id: 3,
            category: "GENERAL_SERVICES", detailed: "GENERAL_SERVICES_OTHER_GENERAL_SERVICES");
        var nielsens = Txn(-12.86m, "NIELSENS", merchant: "Nielsen's", accountId: 9, id: 4,
            category: "FOOD_AND_DRINK", detailed: "FOOD_AND_DRINK_GROCERIES");
        Assert.False(SpendReviewRules.IsPassThroughLeg(nielsens, vpnCharge, vpn));
    }

    [Fact]
    public void EndedExpense_DoesNotCoverLaterCharges()
    {
        var litter = new Expense
        {
            Name = "Litter",
            Amount = 24m,
            AmountPolicy = AmountPolicies.Fixed,
            IsActive = true,
            PaymentAccountId = 1,
            EndDate = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)
        };
        var today = new DateOnly(2026, 12, 20);
        Assert.True(SpendReviewRules.HasEnded(litter, today));
        Assert.False(SpendReviewRules.IsCurrent(litter, today));
        Assert.False(SpendReviewRules.CoversExpense(litter, Txn(-24m, "LITTER", accountId: 1), today));
    }

    [Fact]
    public void AssignExclusive_GivesASharedAliasChargeToTheCloserFixedAmount()
    {
        var windshield = new Expense
        {
            Id = 1,
            Name = "Windshield Insurance",
            Amount = 17.08m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "Tesla",
            IsActive = true
        };
        var fsd = new Expense
        {
            Id = 2,
            Name = "Full Self Driving",
            Amount = 105.68m,
            AmountPolicy = AmountPolicies.Fixed,
            MatchAlias = "Tesla",
            IsActive = true
        };
        var insurance = Txn(-17.08m, "TESLA INSURANCE", merchant: "Tesla", id: 11);
        var subscription = Txn(-105.68m, "TESLA FSD", merchant: "Tesla", id: 12);
        var charger = Txn(-9.15m, "TESLA SUPERCHARGER", merchant: "Tesla", id: 13);
        var assigned = SpendReviewRules.AssignExclusive(
            [windshield, fsd],
            [insurance, subscription, charger],
            new Dictionary<int, HashSet<int>>(),
            new Dictionary<int, BankTransaction> { [11] = insurance, [12] = subscription, [13] = charger },
            new DateOnly(2026, 12, 20));

        Assert.Equal(11, Assert.Single(assigned[1]).Id);
        Assert.Equal(12, Assert.Single(assigned[2]).Id);
        Assert.DoesNotContain(assigned.Values.SelectMany(v => v), t => t.Id == 13);
    }

    [Fact]
    public void ObservedOccurrenceAmount_KeepsYearlyChargesInYearlyUnits()
    {
        var yearly = new Expense { Amount = 325m, Frequency = "Yearly", AmountPolicy = AmountPolicies.Fixed };
        var observed = SpendReviewRules.ObservedOccurrenceAmount(yearly, [325m], 325m, 90);
        Assert.Equal(325m, observed);
        Assert.True(SpendReviewRules.CadenceExceedsLookback("Yearly", null, 90));

        var monthly = new Expense { Amount = 128.84m, Frequency = "Monthly", AmountPolicy = AmountPolicies.Fixed };
        Assert.Equal(158.99m, SpendReviewRules.ObservedOccurrenceAmount(monthly, [158.99m, 158.99m, 158.99m], 476.97m, 90));

        var groceries = new Expense { Amount = 100m, Frequency = "Monthly", AmountPolicy = AmountPolicies.Estimate };
        var scaled = SpendReviewRules.ObservedOccurrenceAmount(groceries, [180m, 190m, 200m], 570m, 90);
        Assert.True(scaled > 100m);
    }

    [Fact]
    public void CategoryAndMerchantFilters_MatchLabelsRawValuesAndSubstrings()
    {
        Assert.True(SpendReviewRules.MatchesCategoryFilter(
            "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", "Restaurants"));
        Assert.True(SpendReviewRules.MatchesCategoryFilter(
            "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", "food and drink restaurant"));
        Assert.True(SpendReviewRules.MatchesCategoryFilter(
            "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT", "FOOD_AND_DRINK"));
        Assert.True(SpendReviewRules.MatchesCategoryFilter(null, null, "Uncategorized"));
        Assert.True(SpendReviewRules.MatchesCategoryFilter("TRAVEL", "TRAVEL_FLIGHTS", null));
        Assert.False(SpendReviewRules.MatchesCategoryFilter(
            "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES", "Restaurants"));
        Assert.False(SpendReviewRules.MatchesCategoryFilter(
            "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES", "!!!"));

        Assert.True(SpendReviewRules.MatchesMerchantFilter("Cheesecake Factory", "THE CHEESECAKE FACTORY 123", "cheesecake"));
        Assert.True(SpendReviewRules.MatchesMerchantFilter(null, "SQ *BLUE BOTTLE", "blue bottle"));
        Assert.True(SpendReviewRules.MatchesMerchantFilter("Target", "TARGET", " "));
        Assert.False(SpendReviewRules.MatchesMerchantFilter("Target", "TARGET", "Walmart"));

        Assert.Equal(42.50m, SpendReviewRules.OutflowSpend(-42.50m));
        Assert.Equal(0m, SpendReviewRules.OutflowSpend(18m));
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
        bool pending = false,
        string? category = null,
        string? detailed = null,
        int id = 0) => new()
    {
        Id = id,
        Amount = amount,
        Name = name,
        MerchantName = merchant,
        AccountId = accountId,
        Pending = pending,
        CategoryPrimary = category,
        CategoryDetailed = detailed,
        PostedDate = new DateOnly(2026, 12, 1)
    };
}
