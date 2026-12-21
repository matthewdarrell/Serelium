using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api.V1;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiBankTransactionCategoryTests
{
    [Fact]
    public async Task Categories_RequireAKey_AndStayInsideTheWorkspace()
    {
        using var factory = new BudgetApiFactory();
        using var anonymous = ApiTestUsers.Client(factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/bank-transactions/categories")).StatusCode);

        await using var owner = await World.Start("iso-owner");
        var today = UtcToday();
        await owner.Ingest(Charge("cc-1", owner.AccountId, today.AddDays(-2), -48.20m,
            "THE CHEESECAKE FACTORY 001", "Cheesecake Factory", "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"));

        var other = await ApiTestUsers.SeedAsync(owner.Factory, "iso-other");
        using var stranger = ApiTestUsers.Client(owner.Factory, other.ApiKey);
        var foreign = await stranger.GetFromJsonAsync<BankTransactionCategoryAudit>(
            "/api/v1/bank-transactions/categories", ApiTestUsers.Json);
        Assert.NotNull(foreign);
        Assert.Equal(0, foreign!.CategoryCount);
        Assert.Empty(foreign.Categories);
        Assert.Equal(0, foreign.TotalTransactionCount);

        var plan = await ApiTestUsers.PostAsync<PlanResponse>(owner.Client, "/api/v1/plans", new { name = "What if" });
        using var planned = ApiTestUsers.Client(owner.Factory, owner.User.ApiKey);
        planned.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await planned.GetAsync("/api/v1/bank-transactions/categories")).StatusCode);

        using var scope = owner.Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IPlanContextService>().SetActivePlan(plan.Id, plan.Name);
        var service = scope.ServiceProvider.GetRequiredService<IBankTransactionService>();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetCategoryAuditAsync(new BankTransactionCategoryQuery()));
        Assert.Contains("real budget", ex.Message);
    }

    [Fact]
    public async Task Categories_CollapseRepeatedMerchants_AndKeepSampleRawName()
    {
        await using var world = await World.Start("dedup");
        var today = UtcToday();
        var first = today.AddDays(-20);
        var last = today.AddDays(-2);
        await world.Ingest(
            Charge("cf-1", world.AccountId, first, -40.00m, "THE CHEESECAKE FACTORY #101", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("cf-2", world.AccountId, today.AddDays(-12), -55.50m, "THE CHEESECAKE FACTORY #202", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("cf-3", world.AccountId, last, -44.50m, "CHEESECAKE FACTORY NYC", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("st-1", world.AccountId, today.AddDays(-5), -12.00m, "STARBUCKS 9988", "Starbucks",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_COFFEE"),
            Charge("raw-1", world.AccountId, today.AddDays(-6), -8.00m, "SQ *BLUE BOTTLE ID: 99887766", null,
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_COFFEE"),
            Charge("raw-2", world.AccountId, today.AddDays(-7), -8.50m, "---", null,
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_OTHER"));

        var audit = await world.Audit();
        Assert.Equal(today.AddDays(-BankTransactionService.DefaultCategoryLookbackDays), audit.WindowStart);
        Assert.Equal(today, audit.WindowEnd);
        Assert.Equal(3, audit.CategoryCount);
        Assert.Equal(6, audit.TotalTransactionCount);
        Assert.Equal(4, audit.UniqueMerchantCount);
        Assert.Equal(168.50m, audit.TotalSpend);

        var restaurants = Assert.Single(audit.Categories, c => c.CategoryDetailed == "FOOD_AND_DRINK_RESTAURANT");
        Assert.Equal("Food and drink restaurant", restaurants.Category);
        Assert.Equal("FOOD_AND_DRINK", restaurants.CategoryPrimary);
        Assert.Equal(140.00m, restaurants.TotalSpend);
        Assert.Equal(3, restaurants.TransactionCount);
        Assert.Equal(1, restaurants.UniqueMerchantCount);
        Assert.False(restaurants.IsCovered);
        Assert.Empty(restaurants.CoveredByExpenseIds);

        var merchant = Assert.Single(restaurants.Merchants);
        Assert.Equal("Cheesecake Factory", merchant.MerchantName);
        Assert.Equal("CHEESECAKE FACTORY NYC", merchant.SampleRawName);
        Assert.Equal(3, merchant.TransactionCount);
        Assert.Equal(140.00m, merchant.TotalSpend);
        Assert.Equal(46.67m, merchant.AverageAmount);
        Assert.Equal(first, merchant.FirstSeen);
        Assert.Equal(last, merchant.LastSeen);

        Assert.Equal(restaurants.Category, audit.Categories[0].Category);
        Assert.True(audit.Categories[0].TotalSpend >= audit.Categories[1].TotalSpend);

        var coffee = Assert.Single(audit.Categories, c => c.CategoryDetailed == "FOOD_AND_DRINK_COFFEE");
        Assert.Contains(coffee.Merchants, m => m.MerchantName.Contains("BLUE BOTTLE", StringComparison.OrdinalIgnoreCase)
            || m.SampleRawName.Contains("BLUE BOTTLE", StringComparison.OrdinalIgnoreCase));
        var other = Assert.Single(audit.Categories, c => c.CategoryDetailed == "GENERAL_MERCHANDISE_OTHER");
        Assert.Equal("---", Assert.Single(other.Merchants).SampleRawName);
    }

    [Fact]
    public async Task Categories_ExcludePendingIncomeRefundsTransfersAndCardPayments_UnlessAsked()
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
            Charge("keep-1", world.AccountId, today.AddDays(-3), -22.00m, "WHOLE FOODS", "Whole Foods",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("pend-1", world.AccountId, today.AddDays(-1), -9.00m, "PENDING CAFE", "Cafe",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_COFFEE", pending: true),
            Charge("pay-1", world.AccountId, today.AddDays(-4), 2500.00m, "PAYROLL", "Employer",
                "INCOME", "INCOME_SALARY"),
            Charge("ref-1", world.AccountId, today.AddDays(-4), 18.00m, "REFUND TARGET", "Target",
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_SUPERSTORES"),
            Charge("xf-1", world.AccountId, today.AddDays(-6), -100.00m, "TRANSFER TO SAVINGS", null,
                "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Charge("cc-1", world.AccountId, today.AddDays(-7), -400.00m, "CHASE CREDIT CRD AUTOPAY", null,
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT"),
            Charge("cc-2", card.Id, today.AddDays(-7), 400.00m, "PAYMENT THANK YOU", null,
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_CREDIT_CARD_PAYMENT"));

        var clean = await world.Audit();
        Assert.Equal(1, clean.TotalTransactionCount);
        Assert.Equal(22.00m, clean.TotalSpend);
        Assert.Equal("Food and drink groceries", Assert.Single(clean.Categories).Category);

        var all = await world.Audit("?includeExcluded=true");
        Assert.Equal(7, all.TotalTransactionCount);
        Assert.True(all.CategoryCount > 1);
        Assert.Contains(all.Categories, c => c.Category.Contains("Transfer", StringComparison.OrdinalIgnoreCase)
            || (c.CategoryDetailed ?? "").Contains("TRANSFER", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(all.Categories, c => c.Merchants.Any(m => m.SampleRawName.Contains("PENDING", StringComparison.OrdinalIgnoreCase)
            || m.MerchantName.Contains("Cafe", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Categories_MarkCoverageFromActiveEstimateAndFixedExpenses()
    {
        await using var world = await World.Start("cover");
        var today = UtcToday();
        var dining = await world.Expense("Restaurants", 80m, today.AddDays(-40), "Estimate");
        var netflix = await world.Expense("Netflix", 15.99m, today.AddDays(-40), "Fixed");

        await world.Ingest(
            Charge("cf-1", world.AccountId, today.AddDays(-8), -42.00m, "THE CHEESECAKE FACTORY", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("nf-1", world.AccountId, today.AddDays(-6), -15.99m, "NETFLIX.COM", "Netflix",
                "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES"),
            Charge("ub-1", world.AccountId, today.AddDays(-5), -18.00m, "SHELL OIL", "Shell",
                "TRANSPORTATION", "TRANSPORTATION_GAS"),
            Charge("none-1", world.AccountId, today.AddDays(-4), -7.25m, "CORNER SHOP", "Corner Shop",
                null, null));

        var audit = await world.Audit();
        var restaurants = Assert.Single(audit.Categories, c => c.CategoryDetailed == "FOOD_AND_DRINK_RESTAURANT");
        Assert.True(restaurants.IsCovered);
        Assert.Contains(dining.Id, restaurants.CoveredByExpenseIds);
        Assert.Contains("Restaurants", restaurants.CoveredByExpenseNames);

        var entertainment = Assert.Single(audit.Categories, c => c.CategoryDetailed == "ENTERTAINMENT_TV_AND_MOVIES");
        Assert.True(entertainment.IsCovered);
        Assert.Contains(netflix.Id, entertainment.CoveredByExpenseIds);
        Assert.Contains("Netflix", entertainment.CoveredByExpenseNames);

        var gas = Assert.Single(audit.Categories, c => c.CategoryDetailed == "TRANSPORTATION_GAS");
        Assert.False(gas.IsCovered);
        Assert.Empty(gas.CoveredByExpenseIds);

        var uncategorized = Assert.Single(audit.Categories, c => c.Category == "Uncategorized");
        Assert.False(uncategorized.IsCovered);
        Assert.Null(uncategorized.CategoryPrimary);
        Assert.Null(uncategorized.CategoryDetailed);
    }

    [Fact]
    public async Task Categories_CoveredBy_IgnoresUnrelatedOneOffExpenses()
    {
        await using var world = await World.Start("loose-cover");
        var today = UtcToday();
        var restaurants = await world.Expense("Restaurants", 80m, today.AddDays(-40), "Estimate");
        var groceries = await world.Expense("Groceries", 120m, today.AddDays(-40), "Estimate");
        var grok = await world.Expense("X/Grok", 16m, today.AddDays(-40), "Estimate");
        var cleaner = await world.Expense("House Cleaner", 150m, today.AddDays(-40), "Estimate");
        var fastFood = await world.Expense("Fast Food", 60m, today.AddDays(-40), "Estimate");
        var geico = await world.Expense("Geico", 140m, today.AddDays(-40), "Estimate");

        await world.Ingest(
            Charge("r-1", world.AccountId, today.AddDays(-8), -42.00m, "THE CHEESECAKE FACTORY", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("r-2", world.AccountId, today.AddDays(-6), -18.00m, "CHIPOTLE 441", "Chipotle",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("r-3", world.AccountId, today.AddDays(-4), -16.00m, "XAI GROK SUBSCRIPTION", "X Grok",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("g-1", world.AccountId, today.AddDays(-7), -54.00m, "WHOLE FOODS MARKET", "Whole Foods",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g-2", world.AccountId, today.AddDays(-5), -61.00m, "SAFEWAY 221", "Safeway",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g-3", world.AccountId, today.AddDays(-3), -16.00m, "GROK XAI", "X Grok",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("h-1", world.AccountId, today.AddDays(-9), -45.00m, "GREAT CLIPS", "Great Clips",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"),
            Charge("h-2", world.AccountId, today.AddDays(-2), -140.00m, "GEICO AUTO", "Geico",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"));

        var audit = await world.Audit();
        var restaurantRow = Assert.Single(audit.Categories, c => c.CategoryDetailed == "FOOD_AND_DRINK_RESTAURANT");
        Assert.True(restaurantRow.IsCovered);
        Assert.Equal([restaurants.Id], restaurantRow.CoveredByExpenseIds);
        Assert.Equal(["Restaurants"], restaurantRow.CoveredByExpenseNames);
        Assert.DoesNotContain(grok.Id, restaurantRow.CoveredByExpenseIds);
        Assert.DoesNotContain(cleaner.Id, restaurantRow.CoveredByExpenseIds);

        var groceryRow = Assert.Single(audit.Categories, c => c.CategoryDetailed == "FOOD_AND_DRINK_GROCERIES");
        Assert.True(groceryRow.IsCovered);
        Assert.Equal([groceries.Id], groceryRow.CoveredByExpenseIds);
        Assert.Equal(["Groceries"], groceryRow.CoveredByExpenseNames);
        Assert.DoesNotContain(fastFood.Id, groceryRow.CoveredByExpenseIds);
        Assert.DoesNotContain(grok.Id, groceryRow.CoveredByExpenseIds);

        var hair = Assert.Single(audit.Categories, c => c.CategoryDetailed == "PERSONAL_CARE_HAIR_AND_BEAUTY");
        Assert.False(hair.IsCovered);
        Assert.Empty(hair.CoveredByExpenseIds);
        Assert.DoesNotContain(geico.Id, hair.CoveredByExpenseIds);
        Assert.DoesNotContain("Geico", hair.CoveredByExpenseNames);
    }

    [Fact]
    public async Task Categories_CoveredBy_IgnoresUnaliasedFixedAmountMatches()
    {
        await using var world = await World.Start("fixed-amount");
        var today = UtcToday();
        var geico = await world.Expense("Geico", 132.95m, today.AddDays(-40), "Fixed");
        var grok = await world.Expense("X/Grok", 16.00m, today.AddDays(-40), "Fixed");
        var fee = await world.Expense("X1 Cardholder Fee", 3.50m, today.AddDays(-40), "Unset");
        var netflix = await world.Expense("Netflix", 15.99m, today.AddDays(-40), "Fixed");

        await world.Ingest(
            Charge("h-1", world.AccountId, today.AddDays(-9), -132.95m, "FACE CARD", "Face Card",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"),
            Charge("h-2", world.AccountId, today.AddDays(-2), -128.00m, "FACE CARD SALON", "Face Card",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"),
            Charge("l-1", world.AccountId, today.AddDays(-8), -16.00m, "STUDENT LOAN PAYMENT", "Student Loan",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT"),
            Charge("l-2", world.AccountId, today.AddDays(-3), -16.25m, "STUDENT LN PMT", "Student Loan",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT"),
            Charge("a-1", world.AccountId, today.AddDays(-7), -3.50m, "ATM FEE", "ATM",
                "BANK_FEES", "BANK_FEES_ATM_FEES"),
            Charge("a-2", world.AccountId, today.AddDays(-1), -3.00m, "ATM WITHDRAWAL FEE", "ATM",
                "BANK_FEES", "BANK_FEES_ATM_FEES"),
            Charge("n-1", world.AccountId, today.AddDays(-6), -15.99m, "NETFLIX.COM", "Netflix",
                "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES"));

        var audit = await world.Audit("?includeExcluded=true");
        var hair = Assert.Single(audit.Categories, c => c.CategoryDetailed == "PERSONAL_CARE_HAIR_AND_BEAUTY");
        Assert.False(hair.IsCovered);
        Assert.DoesNotContain(geico.Id, hair.CoveredByExpenseIds);

        var loans = Assert.Single(audit.Categories, c => c.CategoryDetailed == "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT");
        Assert.DoesNotContain(grok.Id, loans.CoveredByExpenseIds);

        var atm = Assert.Single(audit.Categories, c => c.CategoryDetailed == "BANK_FEES_ATM_FEES");
        Assert.False(atm.IsCovered);
        Assert.DoesNotContain(fee.Id, atm.CoveredByExpenseIds);
        Assert.DoesNotContain("X1 Cardholder Fee", atm.CoveredByExpenseNames);

        var tv = Assert.Single(audit.Categories, c => c.CategoryDetailed == "ENTERTAINMENT_TV_AND_MOVIES");
        Assert.True(tv.IsCovered);
        Assert.Contains(netflix.Id, tv.CoveredByExpenseIds);
    }

    [Fact]
    public async Task Categories_ModelYLease_CoversCarLoanPayments()
    {
        await using var world = await World.Start("model-y");
        var today = UtcToday();
        var lease = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/expenses", new
        {
            name = "Model Y Lease",
            amount = 643.82m,
            startDate = Iso(today.AddDays(-80)),
            frequency = "Monthly",
            categoryId = world.CategoryId,
            paymentAccountId = world.AccountId,
            amountPolicy = "Fixed",
            matchAlias = "Tesla Finance|Tesla"
        });
        var geico = await world.Expense("Geico", 132.95m, today.AddDays(-40), "Fixed");
        var grok = await world.Expense("X/Grok", 16.00m, today.AddDays(-40), "Fixed");

        await world.Ingest(
            Charge("lease-1", world.AccountId, today.AddDays(-62), -643.82m, "TESLA FINANCE", "Tesla Finance",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_CAR_PAYMENT"),
            Charge("lease-2", world.AccountId, today.AddDays(-31), -643.82m, "TESLA FINANCE", "Tesla Finance",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_CAR_PAYMENT"),
            Charge("lease-3", world.AccountId, today.AddDays(-2), -643.82m, "TESLA MOTORS MODEL Y", "Tesla",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_CAR_PAYMENT"),
            Charge("sc-1", world.AccountId, today.AddDays(-20), -12.40m, "TESLA SUPERCHARGER", "Tesla",
                "GENERAL_SERVICES", "GENERAL_SERVICES_AUTOMOTIVE"),
            Charge("sc-2", world.AccountId, today.AddDays(-12), -18.10m, "TESLA SUPERCHARGER", "Tesla",
                "GENERAL_SERVICES", "GENERAL_SERVICES_AUTOMOTIVE"),
            Charge("sc-3", world.AccountId, today.AddDays(-4), -9.50m, "TESLA SUPERCHARGER", "Tesla",
                "GENERAL_SERVICES", "GENERAL_SERVICES_AUTOMOTIVE"),
            Charge("h-1", world.AccountId, today.AddDays(-9), -132.95m, "FACE CARD", "Face Card",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"),
            Charge("h-2", world.AccountId, today.AddDays(-2), -128.00m, "FACE CARD SALON", "Face Card",
                "PERSONAL_CARE", "PERSONAL_CARE_HAIR_AND_BEAUTY"),
            Charge("l-1", world.AccountId, today.AddDays(-8), -16.00m, "STUDENT LOAN PAYMENT", "Student Loan",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT"),
            Charge("l-2", world.AccountId, today.AddDays(-3), -16.25m, "STUDENT LN PMT", "Student Loan",
                "LOAN_PAYMENTS", "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT"));

        var audit = await world.Audit("?includeExcluded=true");
        var car = Assert.Single(audit.Categories, c => c.CategoryDetailed == "LOAN_PAYMENTS_CAR_PAYMENT");
        Assert.True(car.IsCovered);
        Assert.Contains(lease.Id, car.CoveredByExpenseIds);
        Assert.Contains("Model Y Lease", car.CoveredByExpenseNames);

        var automotive = Assert.Single(audit.Categories, c => c.CategoryDetailed == "GENERAL_SERVICES_AUTOMOTIVE");
        Assert.DoesNotContain(lease.Id, automotive.CoveredByExpenseIds);

        var hair = Assert.Single(audit.Categories, c => c.CategoryDetailed == "PERSONAL_CARE_HAIR_AND_BEAUTY");
        Assert.DoesNotContain(geico.Id, hair.CoveredByExpenseIds);

        var student = Assert.Single(audit.Categories, c => c.CategoryDetailed == "LOAN_PAYMENTS_STUDENT_LOAN_PAYMENT");
        Assert.DoesNotContain(grok.Id, student.CoveredByExpenseIds);
        Assert.DoesNotContain(lease.Id, student.CoveredByExpenseIds);
    }

    [Fact]
    public async Task Categories_HonorAccountWindowAndRejectBadBounds()
    {
        await using var world = await World.Start("window");
        var today = UtcToday();
        var savings = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new
        {
            type = "Savings",
            name = "Savings",
            balance = 800
        });
        await world.Ingest(
            Charge("ck-1", world.AccountId, today.AddDays(-3), -11.00m, "CAFE", "Cafe",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_COFFEE"),
            Charge("sv-1", savings.Id, today.AddDays(-3), -30.00m, "HARDWARE", "Hardware",
                "HOME_IMPROVEMENT", "HOME_IMPROVEMENT_HARDWARE"),
            Charge("old-1", world.AccountId, today.AddDays(-120), -50.00m, "OLD SHOP", "Old Shop",
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_OTHER"));

        var scoped = await world.Audit($"?accountId={world.AccountId}");
        Assert.Equal(1, scoped.TotalTransactionCount);
        Assert.Equal("Cafe", Assert.Single(Assert.Single(scoped.Categories).Merchants).MerchantName);

        var custom = await world.Audit($"?from={Iso(today.AddDays(-10))}&to={Iso(today)}");
        Assert.Equal(today.AddDays(-10), custom.WindowStart);
        Assert.Equal(2, custom.TotalTransactionCount);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync($"/api/v1/bank-transactions/categories?from={Iso(today)}&to={Iso(today.AddDays(-1))}")).StatusCode);
        var fourHundred = await world.Audit($"?from={Iso(today.AddDays(-400))}&to={Iso(today)}");
        Assert.Equal(400, fourHundred.WindowDays);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync($"/api/v1/bank-transactions/categories?from={Iso(today.AddDays(-731))}&to={Iso(today)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await world.Client.GetAsync("/api/v1/bank-transactions/categories?accountId=999999")).StatusCode);
    }

    [Fact]
    public async Task List_FiltersByCategoryMerchantAndOffset_AndKeepsDefaultBehavior()
    {
        await using var world = await World.Start("list");
        var today = UtcToday();
        await world.Ingest(
            Charge("a-1", world.AccountId, today.AddDays(-1), -10.00m, "THE CHEESECAKE FACTORY", "Cheesecake Factory",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("a-2", world.AccountId, today.AddDays(-2), -11.00m, "STARBUCKS STORE", "Starbucks",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_COFFEE"),
            Charge("a-3", world.AccountId, today.AddDays(-3), -12.00m, "SHELL OIL", "Shell",
                "TRANSPORTATION", "TRANSPORTATION_GAS"),
            Charge("a-4", world.AccountId, today.AddDays(-4), -13.00m, "CORNER SHOP", null, null, null));

        var defaults = await world.List("");
        Assert.Equal(4, defaults.Count);
        Assert.Equal("a-1", defaults[0].ProviderTxnId);

        var restaurants = await world.List("?category=Restaurants");
        Assert.Single(restaurants);
        Assert.Equal("a-1", restaurants[0].ProviderTxnId);

        var detailed = await world.List("?category=FOOD_AND_DRINK_RESTAURANT");
        Assert.Single(detailed);

        var merchant = await world.List("?merchant=cheese");
        Assert.Single(merchant);
        Assert.Equal("Cheesecake Factory", merchant[0].MerchantName);

        var rawName = await world.List("?merchant=corner");
        Assert.Single(rawName);
        Assert.Equal("a-4", rawName[0].ProviderTxnId);

        var page = await world.List("?limit=2&offset=1");
        Assert.Equal(2, page.Count);
        Assert.Equal("a-2", page[0].ProviderTxnId);
        Assert.Equal("a-3", page[1].ProviderTxnId);

        var pastEnd = await world.List("?limit=2&offset=10");
        Assert.Empty(pastEnd);

        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/bank-transactions?offset=-1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/bank-transactions?limit=0")).StatusCode);
    }

    [Fact]
    public async Task Onboarding_DocumentsCategoryAuditAndDrillDown()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var json = await client.GetStringAsync("/api/v1/onboarding");
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("categoryAudit", out var section));
        var text = section.GetRawText();
        Assert.Contains("/bank-transactions/categories", text);
        Assert.Contains("includeExcluded", text);
        Assert.Contains("sampleRawName", text);
        Assert.Contains("monthlyEquivalent", text);
        Assert.Contains("effectiveDays", text);
        Assert.Contains("days=30", text);
        Assert.Contains("offset", text);

        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        Assert.Contains("## Category audit", markdown);
        Assert.Contains("GET /api/v1/bank-transactions/categories", markdown);
        Assert.Contains("GET /api/v1/bank-transactions", markdown);
    }

    [Fact]
    public void ResolveCategoryWindow_DefaultsAndRejectsInvertedOrLongRanges()
    {
        var today = new DateOnly(2026, 12, 21);
        var defaults = BankTransactionService.ResolveCategoryWindow(null, null, today);
        Assert.Equal(today.AddDays(-90), defaults.Start);
        Assert.Equal(today, defaults.End);

        var fromOnly = BankTransactionService.ResolveCategoryWindow(today.AddDays(-10), null, today);
        Assert.Equal(today, fromOnly.End);

        var toOnly = BankTransactionService.ResolveCategoryWindow(null, today.AddDays(-5), today);
        Assert.Equal(today.AddDays(-95), toOnly.Start);

        Assert.Throws<ArgumentException>(() =>
            BankTransactionService.ResolveCategoryWindow(today, today.AddDays(-1), today));
        var fourHundred = BankTransactionService.ResolveCategoryWindow(today.AddDays(-400), today, today);
        Assert.Equal(today.AddDays(-400), fourHundred.Start);
        Assert.Throws<ArgumentException>(() =>
            BankTransactionService.ResolveCategoryWindow(today.AddDays(-731), today, today));
    }

    [Fact]
    public async Task Categories_HonorDaysAndExplicitDates_AndScalePartialHistory()
    {
        await using var world = await World.Start("windows");
        var today = UtcToday();
        var oldest = today.AddDays(-89);
        await world.Ingest(
            Charge("g1", world.AccountId, oldest, -90m, "SAFEWAY", "Safeway",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g2", world.AccountId, today.AddDays(-40), -90m, "KROGER", "Kroger",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g3", world.AccountId, today.AddDays(-10), -90m, "WHOLE FOODS", "Whole Foods",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g4", world.AccountId, today.AddDays(-2), -90m, "TRADER JOES", "Trader Joe's",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("old", world.AccountId, today.AddDays(-200), -25m, "COSTCO", "Costco",
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_OTHER"),
            Charge("ancient", world.AccountId, today.AddDays(-400), -15m, "TARGET", "Target",
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_OTHER"));

        var defaults = await world.Audit();
        Assert.Equal(90, defaults.WindowDays);
        Assert.Equal(today.AddDays(-90), defaults.WindowStart);
        Assert.Equal(today, defaults.WindowEnd);

        var thirty = await world.Audit("?days=30");
        Assert.Equal(30, thirty.WindowDays);
        Assert.Equal(2, thirty.TotalTransactionCount);

        var year = await world.Audit("?days=365");
        Assert.Equal(365, year.WindowDays);
        Assert.Equal(today.AddDays(-400), year.EarliestTransactionDate);
        Assert.Equal(365, year.EffectiveDays);
        Assert.Equal(5, year.TotalTransactionCount);

        var twoYears = await world.Audit("?days=730");
        Assert.Equal(730, twoYears.WindowDays);
        Assert.Equal(6, twoYears.TotalTransactionCount);

        var custom = await world.Audit($"?startDate={Iso(today.AddDays(-50))}&endDate={Iso(today)}");
        Assert.Equal(today.AddDays(-50), custom.WindowStart);
        Assert.Equal(50, custom.WindowDays);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync("/api/v1/bank-transactions/categories?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync("/api/v1/bank-transactions/categories?days=731")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync(
                $"/api/v1/bank-transactions/categories?days=90&startDate={Iso(today.AddDays(-10))}&endDate={Iso(today)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await world.Client.GetAsync(
                $"/api/v1/bank-transactions/categories?startDate={Iso(today)}&endDate={Iso(today.AddDays(-1))}")).StatusCode);
    }

    [Fact]
    public async Task Categories_PartialHistory_ScalesMonthlyEquivalentToEffectiveDays()
    {
        await using var world = await World.Start("partial");
        var today = UtcToday();
        var oldest = today.AddDays(-89);
        await world.Ingest(
            Charge("g1", world.AccountId, oldest, -90m, "SAFEWAY", "Safeway",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g2", world.AccountId, today.AddDays(-60), -90m, "KROGER", "Kroger",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g3", world.AccountId, today.AddDays(-30), -90m, "WHOLE FOODS", "Whole Foods",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Charge("g4", world.AccountId, today.AddDays(-2), -90m, "TRADER JOES", "Trader Joe's",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"));

        var audit = await world.Audit("?days=365");
        Assert.Equal(365, audit.WindowDays);
        Assert.Equal(oldest, audit.EarliestTransactionDate);
        Assert.Equal(89, audit.EffectiveDays);
        var groceries = Assert.Single(audit.Categories);
        var scaled = BudgetApp.Core.Common.SpendReviewRules.MonthlyEquivalent(360m, 89);
        var distorted = BudgetApp.Core.Common.SpendReviewRules.MonthlyEquivalent(360m, 365);
        Assert.Equal(scaled, groceries.MonthlyEquivalent);
        Assert.True(distorted < groceries.MonthlyEquivalent);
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
        string? category,
        string? detailed,
        bool pending = false) => new
    {
        providerTxnId = id,
        providerAccountId = "prov",
        accountId,
        date = Iso(date),
        amount,
        name,
        merchantName = merchant,
        categoryPrimary = category,
        categoryDetailed = detailed,
        pending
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
            var user = await ApiTestUsers.SeedAsync(factory, "cats-" + suffix);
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

        public Task<RecurringItemResponse> Expense(string name, decimal amount, DateOnly start, string policy) =>
            ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/expenses", new
            {
                name,
                amount,
                startDate = Iso(start),
                frequency = "Monthly",
                categoryId = CategoryId,
                paymentAccountId = AccountId,
                amountPolicy = policy
            });

        public async Task<BankTransactionCategoryAudit> Audit(string query = "")
        {
            var response = await Client.GetAsync("/api/v1/bank-transactions/categories" + query);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<BankTransactionCategoryAudit>(text, ApiTestUsers.Json)!;
        }

        public async Task<List<BankTransactionDto>> List(string query)
        {
            var response = await Client.GetAsync("/api/v1/bank-transactions" + query);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<List<BankTransactionDto>>(text, ApiTestUsers.Json)!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }
}
