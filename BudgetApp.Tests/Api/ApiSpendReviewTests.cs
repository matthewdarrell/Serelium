using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiSpendReviewTests
{
    [Fact]
    public async Task Review_RequiresAKey_AndRejectsAPlanHeader()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/spend-review")).StatusCode);

        var user = await ApiTestUsers.SeedAsync(factory, "review-auth");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "What if" });
        client.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        var planned = await client.GetAsync("/api/v1/spend-review");
        Assert.Equal(HttpStatusCode.BadRequest, planned.StatusCode);
    }

    [Fact]
    public async Task Review_DefaultsToNinetyDays_AndRejectsInvalidWindows()
    {
        await using var world = await World.Start("lookback");
        var today = UtcToday();
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?days=731")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?lookbackDays=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?lookbackDays=731")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync(
            $"/api/v1/spend-review?startDate={Iso(today)}&endDate={Iso(today.AddDays(-1))}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync(
            $"/api/v1/spend-review?startDate={Iso(today.AddDays(-731))}&endDate={Iso(today)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync(
            $"/api/v1/spend-review?days=90&startDate={Iso(today.AddDays(-30))}&endDate={Iso(today)}")).StatusCode);

        var ok = await world.Review();
        Assert.Equal(90, ok.LookbackDays);
        Assert.Equal(90, ok.WindowDays);
        Assert.Equal(90, ok.EffectiveDays);
        Assert.Null(ok.EarliestTransactionDate);
        Assert.Equal(today.AddDays(-90), ok.WindowStart);
        Assert.Equal(today, ok.WindowEnd);
        Assert.Equal(100m, ok.UnbudgetedCategoryMinMonthly);

        var alias = await world.Review("?lookbackDays=30");
        Assert.Equal(30, alias.WindowDays);
        Assert.Equal(today.AddDays(-30), alias.WindowStart);
    }

    [Fact]
    public async Task Review_HonorsDaysStartDateAndEndDate()
    {
        await using var world = await World.Start("windows");
        var today = UtcToday();
        await world.Ingest(
            Charge("recent", world.AccountId, today.AddDays(-10), -40m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"),
            Charge("mid", world.AccountId, today.AddDays(-50), -40m, "KROGER", "Kroger", "FOOD_AND_DRINK"),
            Charge("old", world.AccountId, today.AddDays(-200), -40m, "COSTCO", "Costco", "FOOD_AND_DRINK"),
            Charge("ancient", world.AccountId, today.AddDays(-400), -40m, "TARGET", "Target", "GENERAL_MERCHANDISE"));

        var thirty = await world.Review("?days=30&unbudgetedCategoryMinMonthly=1");
        Assert.Equal(30, thirty.WindowDays);
        Assert.Equal(today.AddDays(-30), thirty.WindowStart);
        Assert.Equal(today, thirty.WindowEnd);
        Assert.DoesNotContain(thirty.UnbudgetedCategories, row => row.TopMerchants.Contains("Kroger"));
        Assert.Contains(thirty.UnbudgetedCategories, row => row.TopMerchants.Contains("Safeway"));

        var year = await world.Review("?days=365&unbudgetedCategoryMinMonthly=1");
        Assert.Equal(365, year.WindowDays);
        Assert.Contains(year.UnbudgetedCategories, row =>
            row.TopMerchants.Any(m => m.Contains("Costco") || m.Contains("Kroger") || m.Contains("Safeway")));

        var twoYears = await world.Review("?days=730");
        Assert.Equal(730, twoYears.WindowDays);
        Assert.Equal(today.AddDays(-400), twoYears.EarliestTransactionDate);

        var custom = await world.Review($"?startDate={Iso(today.AddDays(-60))}&endDate={Iso(today.AddDays(-40))}");
        Assert.Equal(today.AddDays(-60), custom.WindowStart);
        Assert.Equal(today.AddDays(-40), custom.WindowEnd);
        Assert.Equal(20, custom.WindowDays);

        var startOnly = await world.Review($"?startDate={Iso(today.AddDays(-15))}");
        Assert.Equal(today.AddDays(-15), startOnly.WindowStart);
        Assert.Equal(today, startOnly.WindowEnd);

        var endOnly = await world.Review($"?endDate={Iso(today.AddDays(-5))}&days=10");
        Assert.Equal(today.AddDays(-15), endOnly.WindowStart);
        Assert.Equal(today.AddDays(-5), endOnly.WindowEnd);
        Assert.Equal(10, endOnly.WindowDays);
    }

    [Fact]
    public async Task Review_PartialHistory_ScalesMonthlyAveragesToEffectiveDays()
    {
        await using var world = await World.Start("partial");
        var today = UtcToday();
        var oldest = today.AddDays(-89);
        await world.Ingest(
            Charge("g1", world.AccountId, oldest, -90m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"),
            Charge("g2", world.AccountId, today.AddDays(-60), -90m, "KROGER", "Kroger", "FOOD_AND_DRINK"),
            Charge("g3", world.AccountId, today.AddDays(-30), -90m, "WHOLE FOODS", "Whole Foods", "FOOD_AND_DRINK"),
            Charge("g4", world.AccountId, today.AddDays(-2), -90m, "TRADER JOES", "Trader Joe's", "FOOD_AND_DRINK"));

        var review = await world.Review("?days=365");
        Assert.Equal(365, review.WindowDays);
        Assert.Equal(oldest, review.EarliestTransactionDate);
        Assert.Equal(89, review.EffectiveDays);

        var food = Assert.Single(review.UnbudgetedCategories);
        var scaled = BudgetApp.Core.Common.SpendReviewRules.MonthlyEquivalent(360m, 89);
        var distorted = BudgetApp.Core.Common.SpendReviewRules.MonthlyEquivalent(360m, 365);
        Assert.Equal(scaled, food.MonthlyEquivalentSpend);
        Assert.True(food.MonthlyEquivalentSpend >= 100m);
        Assert.True(distorted < 100m);
        Assert.NotEqual(distorted, food.MonthlyEquivalentSpend);
    }

    [Fact]
    public async Task MissingRecurring_FindsAnUncoveredMonthlySubscription()
    {
        await using var world = await World.Start("missing");
        var today = UtcToday();
        await world.Ingest(
            Charge("nf-1", world.AccountId, today.AddDays(-62), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-2", world.AccountId, today.AddDays(-31), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-3", world.AccountId, today.AddDays(-1), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"));

        var review = await world.Review();
        var finding = Assert.Single(review.MissingRecurring);
        Assert.Equal("netflix", finding.MerchantKey);
        Assert.Equal("Monthly", finding.Frequency);
        Assert.Equal(15.99m, finding.TypicalAmount);
        Assert.Equal(3, finding.OccurrenceCount);
        Assert.Equal(world.AccountId, finding.PrimaryAccountId);
        Assert.Equal("Netflix", finding.SuggestedExpense.Name);
        Assert.Equal(15.99m, finding.SuggestedExpense.Amount);
        Assert.Equal("Fixed", finding.SuggestedExpense.AmountPolicy);
        Assert.Equal(world.CategoryId, finding.SuggestedExpense.CategoryId);

        var created = await world.Client.PostAsJsonAsync("/api/v1/expenses", finding.SuggestedExpense);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task MissingRecurring_IgnoresChargesAlreadyCoveredByAnExpense()
    {
        await using var world = await World.Start("covered");
        var today = UtcToday();
        await world.Expense("Netflix", 15.99m, today.AddDays(-62), "Fixed");
        await world.Ingest(
            Charge("nf-1", world.AccountId, today.AddDays(-62), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-2", world.AccountId, today.AddDays(-31), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-3", world.AccountId, today.AddDays(-1), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"));

        var review = await world.Review();
        Assert.Empty(review.MissingRecurring);
    }

    [Fact]
    public async Task Review_ExcludesIncomeRefundsTransfersAndCardPayments()
    {
        await using var world = await World.Start("exclude");
        var today = UtcToday();
        var card = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            currentBalance = 200,
            creditLimit = 2000
        });

        await world.Ingest(
            Charge("pay", world.AccountId, today.AddDays(-2), 2400m, "PAYROLL ACME", "Acme", "INCOME"),
            Charge("ref", world.AccountId, today.AddDays(-3), 22m, "TARGET REFUND", "Target", "GENERAL_MERCHANDISE"),
            Charge("xfer", world.AccountId, today.AddDays(-4), -300m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT"),
            Charge("ccp", world.AccountId, today.AddDays(-5), -180m, "CHASE CREDIT CRD AUTOPAY", null, "LOAN_PAYMENTS"),
            Charge("card-pay", card.Id, today.AddDays(-5), 180m, "PAYMENT THANK YOU", null, "TRANSFER_IN"),
            Charge("groc", world.AccountId, today.AddDays(-6), -40m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"));

        var review = await world.Review("?unbudgetedCategoryMinMonthly=1");
        Assert.Empty(review.MissingRecurring);
        Assert.DoesNotContain(review.UnbudgetedCategories, row =>
            row.Category.Contains("Transfer", StringComparison.OrdinalIgnoreCase)
            || row.Category.Contains("Income", StringComparison.OrdinalIgnoreCase)
            || row.TopMerchants.Any(m => m.Contains("Chase", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(review.UnbudgetedCategories, row => row.CategoryKey.Contains("food"));
    }

    [Fact]
    public async Task UnbudgetedCategories_HonorTheMonthlyFloor()
    {
        await using var world = await World.Start("threshold");
        var today = UtcToday();
        await world.Ingest(
            Charge("g1", world.AccountId, today.AddDays(-50), -80m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"),
            Charge("g2", world.AccountId, today.AddDays(-33), -90m, "KROGER", "Kroger", "FOOD_AND_DRINK"),
            Charge("g3", world.AccountId, today.AddDays(-12), -100m, "WHOLE FOODS", "Whole Foods", "FOOD_AND_DRINK"),
            Charge("g4", world.AccountId, today.AddDays(-2), -90m, "TRADER JOES", "Trader Joe's", "FOOD_AND_DRINK"),
            Charge("c1", world.AccountId, today.AddDays(-8), -6m, "CORNER CAFE", "Cafe", "FOOD_AND_DRINK"));

        var strict = await world.Review();
        var food = Assert.Single(strict.UnbudgetedCategories);
        Assert.True(food.MonthlyEquivalentSpend >= 100m);
        Assert.Equal("Estimate", food.SuggestedExpense.AmountPolicy);
        Assert.Equal("Monthly", food.SuggestedExpense.Frequency);
        Assert.True(food.SuggestedExpense.Amount >= 100m);
        Assert.Contains(food.TopMerchants, merchant => merchant.Contains("Safeway") || merchant.Contains("Kroger") || merchant.Contains("Whole"));

        var loose = await world.Review("?unbudgetedCategoryMinMonthly=1");
        Assert.True(loose.UnbudgetedCategories.Count >= 1);
    }

    [Fact]
    public async Task BudgetDrift_FlagsMaterialOverspend_AndReturnsAnUpdatePayload()
    {
        await using var world = await World.Start("drift");
        var today = UtcToday();
        var expense = await world.Expense("Groceries", 100m, today.AddDays(-80), "Estimate", "SAFEWAY");
        await world.Ingest(
            Charge("d1", world.AccountId, today.AddDays(-50), -180m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"),
            Charge("d2", world.AccountId, today.AddDays(-30), -190m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"),
            Charge("d3", world.AccountId, today.AddDays(-8), -200m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK"));

        var review = await world.Review();
        var finding = Assert.Single(review.BudgetDrift);
        Assert.Equal(expense.Id, finding.ExpenseId);
        Assert.Equal("OverBudget", finding.Direction);
        Assert.True(finding.ActualMonthly > finding.BudgetedMonthly);
        Assert.True(finding.VariancePercent >= 15m);
        Assert.Equal(expense.Id, finding.SuggestedUpdate.ExpenseId);
        Assert.True(finding.SuggestedUpdate.Amount > 100m);

        var patched = await world.Client.PatchAsync(
            $"/api/v1/expenses/{expense.Id}",
            JsonContent.Create(new { amount = finding.SuggestedUpdate.Amount }));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
    }

    [Fact]
    public async Task BudgetDrift_YearlyCharge_IsComparedAsOneOccurrence_AndSuggestedStaysYearly()
    {
        await using var world = await World.Start("yearly");
        var today = UtcToday();
        var amex = await world.Expense("AMEX Gold Annual Fee", 325m, today.AddDays(-80), "Fixed", "AMEX GOLD", frequency: "Yearly");
        var password = await world.Expense("1Password", 76.73m, today.AddDays(-70), "Fixed", "1PASSWORD", frequency: "Yearly");
        await world.Ingest(
            Charge("amex-1", world.AccountId, today.AddDays(-20), -325m, "AMEX GOLD ANNUAL FEE", "American Express", "GENERAL_SERVICES"),
            Charge("pw-1", world.AccountId, today.AddDays(-12), -76.73m, "1PASSWORD", "1Password", "GENERAL_SERVICES"));

        var review = await world.Review();
        Assert.DoesNotContain(review.BudgetDrift, row => row.ExpenseId == amex.Id || row.ExpenseId == password.Id);

        var jumped = await world.Expense("Domain Renewal", 1000m, today.AddDays(-60), "Fixed", "NAMECHEAP", frequency: "Yearly");
        await world.Ingest(
            Charge("nc-1", world.AccountId, today.AddDays(-8), -1200m, "NAMECHEAP DOMAIN", "Namecheap", "GENERAL_SERVICES"));
        var drifted = await world.Review();
        var finding = Assert.Single(drifted.BudgetDrift, row => row.ExpenseId == jumped.Id);
        Assert.Equal("Yearly", finding.SuggestedUpdate.Frequency);
        Assert.Equal(1200m, finding.SuggestedUpdate.Amount);
        Assert.Equal(100m, finding.ActualMonthly);
    }

    [Fact]
    public async Task BudgetDrift_MonthlyFixedBill_SuggestsTheObservedOccurrenceAmount()
    {
        await using var world = await World.Start("become");
        var today = UtcToday();
        var expense = await world.Expense("Become Health", 128.84m, today.AddDays(-80), "Fixed", "BECOME HEALTH");
        await world.Ingest(
            Charge("bh-1", world.AccountId, today.AddDays(-62), -158.99m, "BECOME HEALTH", "Become Health", "MEDICAL"),
            Charge("bh-2", world.AccountId, today.AddDays(-31), -158.99m, "BECOME HEALTH", "Become Health", "MEDICAL"),
            Charge("bh-3", world.AccountId, today.AddDays(-1), -158.99m, "BECOME HEALTH", "Become Health", "MEDICAL"));

        var review = await world.Review();
        var finding = Assert.Single(review.BudgetDrift, row => row.ExpenseId == expense.Id);
        Assert.Equal("OverBudget", finding.Direction);
        Assert.Equal(158.99m, finding.SuggestedUpdate.Amount);
        Assert.Equal("Monthly", finding.SuggestedUpdate.Frequency);
        Assert.NotEqual(128.84m, finding.SuggestedUpdate.Amount);
    }

    [Fact]
    public async Task BudgetDrift_SharedAlias_DoesNotDoubleCountOrClaimMicroCharges()
    {
        await using var world = await World.Start("alias");
        var today = UtcToday();
        var windshield = await world.Expense("Windshield Insurance", 17.08m, today.AddDays(-80), "Fixed", "Tesla");
        var fsd = await world.Expense("Full Self Driving", 105.68m, today.AddDays(-80), "Fixed", "Tesla");
        var amazonPrime = await world.Expense("Amazon Prime", 16m, today.AddDays(-80), "Fixed", "Amazon");
        var amazonHousehold = await world.Expense("GMA Amazon", 120m, today.AddDays(-80), "Fixed", "Amazon");

        var charges = new List<object>
        {
            Charge("w-1", world.AccountId, today.AddDays(-50), -17.08m, "TESLA INSURANCE", "Tesla", "GENERAL_SERVICES"),
            Charge("f-1", world.AccountId, today.AddDays(-48), -105.68m, "TESLA FSD", "Tesla", "GENERAL_SERVICES"),
            Charge("p-1", world.AccountId, today.AddDays(-40), -16m, "AMAZON PRIME", "Amazon", "GENERAL_MERCHANDISE"),
            Charge("g-1", world.AccountId, today.AddDays(-38), -120m, "AMAZON GMA", "Amazon", "GENERAL_MERCHANDISE")
        };
        for (var i = 0; i < 8; i++)
        {
            charges.Add(Charge($"sc-{i}", world.AccountId, today.AddDays(-30 + i), -4.25m - i * 0.40m, "TESLA SUPERCHARGER", "Tesla", "TRANSPORTATION"));
            charges.Add(Charge($"az-{i}", world.AccountId, today.AddDays(-28 + i), -42.10m, "AMAZON MARKETPLACE", "Amazon", "GENERAL_MERCHANDISE"));
        }
        await world.Ingest(charges.ToArray());

        var review = await world.Review("?driftMinMonthlyAmount=1&driftMinPercent=1");
        Assert.DoesNotContain(review.BudgetDrift, row =>
            row.ExpenseId == windshield.Id || row.ExpenseId == fsd.Id
            || row.ExpenseId == amazonPrime.Id || row.ExpenseId == amazonHousehold.Id);
    }

    [Fact]
    public async Task EstimateExpenses_CoverCategoriesAndMerchantsWithoutAnAlias()
    {
        await using var world = await World.Start("estimate");
        var today = UtcToday();
        await world.Expense("Restaurants", 150m, today.AddDays(-80), "Estimate", frequency: "Weekly");
        await world.Expense("Fast Food", 50m, today.AddDays(-80), "Estimate", frequency: "Weekly");
        await world.Expense("Groceries", 200m, today.AddDays(-80), "Estimate", frequency: "Weekly");
        await world.Expense("Target", 80m, today.AddDays(-80), "Estimate");

        await world.Ingest(
            Charge("r1", world.AccountId, today.AddDays(-20), -46m, "CHIPOTLE", "Chipotle", "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("r2", world.AccountId, today.AddDays(-12), -52m, "LOCAL BISTRO", "Bistro", "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("r3", world.AccountId, today.AddDays(-4), -38m, "SUSHI PLACE", "Sushi", "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("ff1", world.AccountId, today.AddDays(-18), -14m, "MCDONALDS", "McDonald's", "FOOD_AND_DRINK", "FOOD_AND_DRINK_FAST_FOOD"),
            Charge("ff2", world.AccountId, today.AddDays(-9), -11m, "TACO BELL", "Taco Bell", "FOOD_AND_DRINK", "FOOD_AND_DRINK_FAST_FOOD"),
            Charge("g1", world.AccountId, today.AddDays(-16), -88m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g2", world.AccountId, today.AddDays(-6), -92m, "KROGER", "Kroger", "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("t1", world.AccountId, today.AddDays(-14), -64m, "TARGET T-0999", "Target", "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_SUPERSTORES"),
            Charge("t2", world.AccountId, today.AddDays(-3), -71m, "TARGET T-0888", "Target", "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_SUPERSTORES"));

        var review = await world.Review("?unbudgetedCategoryMinMonthly=1");
        Assert.DoesNotContain(review.UnbudgetedCategories, row =>
            row.CategoryKey.Contains("restaurant")
            || row.CategoryKey.Contains("fast food")
            || row.CategoryKey.Contains("grocer")
            || row.TopMerchants.Any(m => m.Contains("Target", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(review.MissingRecurring, row =>
            row.DisplayName.Contains("Target", StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains("Safeway", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MissingRecurring_HonorsCrossAccountCoverage_AndRejectsTripBursts()
    {
        await using var world = await World.Start("cross");
        var today = UtcToday();
        var card = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Bilt",
            currentBalance = 0,
            creditLimit = 10000
        });
        await world.Expense("Astra Tower", 4375m, today.AddDays(-80), "Fixed", "BILT CARD HOUSING");
        await world.Ingest(
            Charge("rent-1", card.Id, today.AddDays(-62), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES"),
            Charge("rent-2", card.Id, today.AddDays(-31), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES"),
            Charge("rent-3", card.Id, today.AddDays(-1), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES"),
            Charge("cz-1", world.AccountId, today.AddDays(-40), -220m, "CAESARS LAS VEGAS", "Caesars", "TRAVEL"),
            Charge("cz-2", world.AccountId, today.AddDays(-39), -85m, "CAESARS LAS VEGAS", "Caesars", "TRAVEL"),
            Charge("cz-3", world.AccountId, today.AddDays(-38), -140m, "CAESARS LAS VEGAS", "Caesars", "TRAVEL"),
            Charge("hs-1", world.AccountId, today.AddDays(-40), -60m, "HORSESHOE LAS VEGAS", "Horseshoe", "TRAVEL"),
            Charge("hs-2", world.AccountId, today.AddDays(-10), -75m, "HORSESHOE LAS VEGAS", "Horseshoe", "TRAVEL"),
            Charge("ub-1", world.AccountId, today.AddDays(-21), -18m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-2", world.AccountId, today.AddDays(-21), -22m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-3", world.AccountId, today.AddDays(-21), -16m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-4", world.AccountId, today.AddDays(-20), -19m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-5", world.AccountId, today.AddDays(-4), -24m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-6", world.AccountId, today.AddDays(-4), -17m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-7", world.AccountId, today.AddDays(-4), -21m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("ub-8", world.AccountId, today.AddDays(-3), -15m, "UBER TRIP", "Uber", "TRANSPORTATION"),
            Charge("yt-1", world.AccountId, today.AddDays(-62), -13.99m, "YOUTUBE PREMIUM", "YouTube", "ENTERTAINMENT"),
            Charge("yt-2", world.AccountId, today.AddDays(-31), -13.99m, "YOUTUBE PREMIUM", "YouTube", "ENTERTAINMENT"),
            Charge("yt-3", world.AccountId, today.AddDays(-1), -13.99m, "YOUTUBE PREMIUM", "YouTube", "ENTERTAINMENT"));

        var review = await world.Review();
        Assert.DoesNotContain(review.MissingRecurring, row =>
            row.DisplayName.Contains("Bilt", StringComparison.OrdinalIgnoreCase)
            || row.MerchantKey.Contains("bilt")
            || row.DisplayName.Contains("Caesars", StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains("Horseshoe", StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains("Uber", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(review.MissingRecurring, row => row.MerchantKey.Contains("youtube"));
    }

    [Fact]
    public async Task UnbudgetedCategories_MonthlyRentStaysCovered_OnThirtyAndSixtyDayWindows()
    {
        await using var world = await World.Start("rent-short");
        var today = UtcToday();
        var card = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Bilt",
            currentBalance = 0,
            creditLimit = 10000
        });
        var rent = await world.Expense("Astra Tower", 4375m, today.AddDays(-120), "Fixed", "BILT CARD HOUSING");
        // Each month posts twice: the alias-matching funding leg on checking and the
        // Bilt card-side rent charge a day or two later. The card leg at -29 pairs
        // with a funding leg at -31, just outside a 30-day window.
        await world.Ingest(
            Charge("fund-1", world.AccountId, today.AddDays(-61), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("fund-2", world.AccountId, today.AddDays(-31), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("fund-3", world.AccountId, today.AddDays(-1), -4375m, "BILT CARD HOUSING", "Bilt", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-1", card.Id, today.AddDays(-59), -4375m, "BPS*BILT RENT", "Bilt Rent", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-2", card.Id, today.AddDays(-29), -4375m, "BPS*BILT RENT", "Bilt Rent", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-3", card.Id, today, -4375m, "BPS*BILT RENT", "Bilt Rent", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("storage", card.Id, today.AddDays(-10), -150m, "PUBLIC STORAGE", "Public Storage", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"));

        foreach (var query in new[]
        {
            "?days=30&unbudgetedCategoryMinMonthly=1",
            $"?startDate={Iso(today.AddDays(-60))}&endDate={Iso(today)}&unbudgetedCategoryMinMonthly=1",
            "?days=90&unbudgetedCategoryMinMonthly=1"
        })
        {
            var review = await world.Review(query);
            var rentRow = Assert.Single(review.UnbudgetedCategories, row => row.CategoryKey.Contains("rent"));
            Assert.Equal(150m, rentRow.TotalSpend);
            Assert.Equal(1, rentRow.TransactionCount);
            Assert.DoesNotContain(review.MissingRecurring, row => row.MerchantKey.Contains("bilt"));
            Assert.DoesNotContain(review.BudgetDrift, row => row.ExpenseId == rent.Id);
        }
    }

    [Fact]
    public async Task UnbudgetedCategories_BiltRentPassThrough_StaysCoveredOnThirtySixtyAndNinetyDayWindows()
    {
        await using var world = await World.Start("rent-passthrough");
        var today = UtcToday();
        var card = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Bilt",
            currentBalance = 0,
            creditLimit = 10000
        });
        await world.Expense("Astra Tower", 4375m, today.AddDays(-120), "Fixed", "BILT CARD HOUSING");
        await world.Ingest(
            Charge("fund-1", world.AccountId, today.AddDays(-61), -4375m, "BILT CARD HOUSING", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("fund-2", world.AccountId, today.AddDays(-31), -4375m, "BILT CARD HOUSING", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("fund-3", world.AccountId, today.AddDays(-1), -4375m, "BILT CARD HOUSING", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-1", card.Id, today.AddDays(-59), -4375m, "Bilt Housing Payment", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-2", card.Id, today.AddDays(-29), -4375m, "Bilt Housing Payment", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("card-3", card.Id, today, -4375m, "Bilt Housing Payment", null, "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"));

        foreach (var query in new[]
        {
            "?days=30&unbudgetedCategoryMinMonthly=1",
            "?days=60&unbudgetedCategoryMinMonthly=1",
            "?days=90&unbudgetedCategoryMinMonthly=1"
        })
        {
            var review = await world.Review(query);
            Assert.DoesNotContain(review.UnbudgetedCategories, row => row.CategoryKey.Contains("rent"));
            Assert.DoesNotContain(review.MissingRecurring, row => row.MerchantKey.Contains("bilt"));
        }
    }

    [Fact]
    public async Task UnbudgetedCategories_UnrelatedSmallChargesNearBudgetedAmount_AreNotPassThroughCovered()
    {
        await using var world = await World.Start("passthrough-unrelated");
        var today = UtcToday();
        var card = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Daily card",
            currentBalance = 0,
            creditLimit = 5000
        });
        await world.Expense("Google One", 2.12m, today.AddDays(-120), "Fixed", "GOOGLE ONE");
        await world.Expense("ExpressVPN", 12.95m, today.AddDays(-120), "Fixed", "EXPRESSVPN");
        await world.Ingest(
            Charge("g1", world.AccountId, today.AddDays(-10), -2.12m, "GOOGLE ONE", null, "GENERAL_SERVICES", "GENERAL_SERVICES_OTHER_GENERAL_SERVICES"),
            Charge("costco", card.Id, today.AddDays(-9), -2.16m, "COSTCO WHSE", "Costco", "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_SUPERSTORES"),
            Charge("v1", world.AccountId, today.AddDays(-20), -12.95m, "EXPRESSVPN", null, "GENERAL_SERVICES", "GENERAL_SERVICES_OTHER_GENERAL_SERVICES"),
            Charge("nielsens", card.Id, today.AddDays(-19), -12.86m, "NIELSENS", "Nielsen's", "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"));

        var review = await world.Review("?days=30&unbudgetedCategoryMinMonthly=1");

        var superstores = Assert.Single(review.UnbudgetedCategories, row => row.CategoryKey.Contains("superstores"));
        Assert.Equal(2.16m, superstores.TotalSpend);
        var groceries = Assert.Single(review.UnbudgetedCategories, row => row.CategoryKey.Contains("groceries"));
        Assert.Equal(12.86m, groceries.TotalSpend);
    }

    [Fact]
    public async Task UnbudgetedCategories_DismissedMerchant_StaysHiddenOnShortWindows()
    {
        await using var world = await World.Start("rent-dismissed");
        var today = UtcToday();
        await world.Ingest(
            Charge("rc-1", world.AccountId, today.AddDays(-61), -2100m, "RENTCAFE PORTAL", "RentCafe", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("rc-2", world.AccountId, today.AddDays(-31), -2100m, "RENTCAFE PORTAL", "RentCafe", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"),
            Charge("rc-3", world.AccountId, today.AddDays(-1), -2100m, "RENTCAFE PORTAL", "RentCafe", "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_RENT"));

        var ninety = await world.Review();
        var finding = Assert.Single(ninety.MissingRecurring);
        Assert.Empty(ninety.UnbudgetedCategories);
        var thirtyBefore = await world.Review("?days=30");
        Assert.Single(thirtyBefore.UnbudgetedCategories);

        var created = await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "Merchant",
            targetKey = finding.MerchantKey
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Empty((await world.Review()).MissingRecurring);
        Assert.Empty((await world.Review()).UnbudgetedCategories);
        Assert.Empty((await world.Review("?days=30")).UnbudgetedCategories);
        Assert.Empty((await world.Review(
            $"?startDate={Iso(today.AddDays(-60))}&endDate={Iso(today)}")).UnbudgetedCategories);
    }

    [Fact]
    public async Task BudgetDrift_IgnoresExpensesWhoseEndDateHasPassed()
    {
        await using var world = await World.Start("ended");
        var today = UtcToday();
        var litter = await world.Expense(
            "Litter",
            24m,
            today.AddDays(-80),
            "Fixed",
            "LITTER",
            endDate: today.AddDays(-21));
        await world.Ingest(
            Charge("lt-1", world.AccountId, today.AddDays(-50), -28m, "LITTER BOX", "Litter", "GENERAL_MERCHANDISE"),
            Charge("lt-2", world.AccountId, today.AddDays(-20), -28m, "LITTER BOX", "Litter", "GENERAL_MERCHANDISE"),
            Charge("lt-3", world.AccountId, today.AddDays(-5), -28m, "LITTER BOX", "Litter", "GENERAL_MERCHANDISE"));

        var review = await world.Review("?driftMinMonthlyAmount=1&driftMinPercent=1");
        Assert.DoesNotContain(review.BudgetDrift, row => row.ExpenseId == litter.Id);
    }

    [Fact]
    public async Task Dismissals_HideFindings_AndExpiredSnoozesResurface()
    {
        await using var world = await World.Start("dismiss");
        var today = UtcToday();
        await world.Ingest(
            Charge("nf-1", world.AccountId, today.AddDays(-62), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-2", world.AccountId, today.AddDays(-31), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"),
            Charge("nf-3", world.AccountId, today.AddDays(-1), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT"));

        var before = await world.Review();
        Assert.Single(before.MissingRecurring);

        var created = await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "Merchant",
            targetKey = "netflix",
            reason = "User already cancelled"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dismissal = await created.Content.ReadFromJsonAsync<SpendReviewDismissalDto>(ApiTestUsers.Json);
        Assert.NotNull(dismissal);
        Assert.True(dismissal!.Permanent);

        var hidden = await world.Review();
        Assert.Empty(hidden.MissingRecurring);
        Assert.Equal(1, hidden.SuppressedDismissalCount);

        var shown = await world.Review("?includeDismissed=true");
        Assert.True(Assert.Single(shown.MissingRecurring).Dismissed);

        var listed = await world.Client.GetFromJsonAsync<List<SpendReviewDismissalDto>>(
            "/api/v1/spend-review/dismissals", ApiTestUsers.Json);
        Assert.Single(listed!);

        await world.WithDb(async db =>
        {
            var row = await db.SpendReviewDismissals.SingleAsync();
            row.SnoozeUntil = DateTime.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        });

        var resurfaced = await world.Review();
        Assert.Single(resurfaced.MissingRecurring);
        Assert.Equal(0, resurfaced.SuppressedDismissalCount);

        var expiredHidden = await world.Client.GetFromJsonAsync<List<SpendReviewDismissalDto>>(
            "/api/v1/spend-review/dismissals", ApiTestUsers.Json);
        Assert.Empty(expiredHidden!);
        var expiredShown = await world.Client.GetFromJsonAsync<List<SpendReviewDismissalDto>>(
            "/api/v1/spend-review/dismissals?includeExpired=true", ApiTestUsers.Json);
        Assert.True(Assert.Single(expiredShown!).Expired);

        var upsert = await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "Merchant",
            targetKey = "Netflix",
            snoozeUntil = DateTime.UtcNow.AddDays(7),
            reason = "Ask again next week"
        });
        Assert.Equal(HttpStatusCode.Created, upsert.StatusCode);
        var snoozed = await world.Review();
        Assert.Empty(snoozed.MissingRecurring);

        var deleted = await world.Client.DeleteAsync($"/api/v1/spend-review/dismissals/{dismissal.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var restored = await world.Review();
        Assert.Single(restored.MissingRecurring);
    }

    [Fact]
    public async Task Dismissals_AreWorkspaceScoped()
    {
        await using var world = await World.Start("iso");
        var created = await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "Category",
            targetKey = "food and drink"
        });
        var dismissal = await created.Content.ReadFromJsonAsync<SpendReviewDismissalDto>(ApiTestUsers.Json);

        var other = await ApiTestUsers.SeedAsync(world.Factory, "iso-other");
        using var stranger = ApiTestUsers.Client(world.Factory, other.ApiKey);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync($"/api/v1/spend-review/dismissals/{dismissal!.Id}")).StatusCode);
        var theirs = await stranger.GetFromJsonAsync<List<SpendReviewDismissalDto>>(
            "/api/v1/spend-review/dismissals", ApiTestUsers.Json);
        Assert.Empty(theirs!);
    }

    [Fact]
    public async Task Onboarding_DocumentsSpendReviewRoutesAndWorkflow()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var json = await client.GetStringAsync("/api/v1/onboarding");
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("spendReview", out var section));
        var text = section.GetRawText();
        Assert.Contains("/spend-review", text);
        Assert.Contains("lookbackDays", text);
        Assert.Contains("effectiveDays", text);
        Assert.Contains("days=30", text);
        Assert.Contains("unbudgetedCategoryMinMonthly", text);
        Assert.Contains("missingRecurring", text);
        Assert.Contains("suggestedExpense", text);
        Assert.Contains("dismissals", text);

        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        Assert.Contains("## Spend review", markdown);
        Assert.Contains("GET /api/v1/spend-review", markdown);
        Assert.Contains("POST /api/v1/spend-review/dismissals", markdown);
    }

    private static DateOnly UtcToday() => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    private static object Charge(
        string id,
        int accountId,
        DateOnly date,
        decimal amount,
        string name,
        string? merchant,
        string category,
        string? detailed = null) => new
    {
        providerTxnId = id,
        providerAccountId = "prov",
        accountId,
        date = date.ToString("yyyy-MM-dd"),
        amount,
        name,
        merchantName = merchant,
        categoryPrimary = category,
        categoryDetailed = detailed,
        pending = false
    };

    private sealed class World : IAsyncDisposable
    {
        public required BudgetApiFactory Factory { get; init; }
        public required HttpClient Client { get; init; }
        public required ApiUser User { get; init; }
        public int AccountId { get; init; }
        public int CategoryId { get; init; }

        public static async Task<World> Start(string suffix)
        {
            var factory = new BudgetApiFactory();
            var user = await ApiTestUsers.SeedAsync(factory, "review-" + suffix);
            var client = ApiTestUsers.Client(factory, user.ApiKey);
            var account = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Checking",
                name = "Checking",
                balance = 2000
            });
            var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
            {
                name = "Household",
                type = "Flexible"
            });
            return new World
            {
                Factory = factory,
                Client = client,
                User = user,
                AccountId = account.Id,
                CategoryId = category.Id
            };
        }

        public async Task Ingest(params object[] transactions)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new { transactions });
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
        }

        public async Task<RecurringItemResponse> Expense(
            string name,
            decimal amount,
            DateOnly start,
            string policy,
            string? alias = null,
            string frequency = "Monthly",
            DateOnly? endDate = null)
        {
            return await ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/expenses", new
            {
                name,
                amount,
                startDate = start.ToString("yyyy-MM-dd"),
                endDate = endDate?.ToString("yyyy-MM-dd"),
                frequency,
                categoryId = CategoryId,
                paymentAccountId = AccountId,
                amountPolicy = policy,
                matchAlias = alias
            });
        }

        public async Task<SpendReviewResult> Review(string query = "")
        {
            var response = await Client.GetAsync("/api/v1/spend-review" + query);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<SpendReviewResult>(text, ApiTestUsers.Json)!;
        }

        public async Task WithDb(Func<BudgetDbContext, Task> action)
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            db.SetWorkspaceContext(User.WorkspaceId);
            await action(db);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }
}
