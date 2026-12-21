using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiIncomeTransferReviewTests
{
    [Fact]
    public async Task IncomeReview_FindsMissingPaychecks_AndIgnoresRefundsAndTransfers()
    {
        await using var world = await World.Start("missing-income");
        var today = UtcToday();
        await world.Ingest(
            Deposit("pay-1", world.CheckingId, today.AddDays(-62), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-2", world.CheckingId, today.AddDays(-31), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-3", world.CheckingId, today.AddDays(-1), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("ref-1", world.CheckingId, today.AddDays(-10), 22m, "TARGET REFUND", "Target", "GENERAL_MERCHANDISE", null),
            Deposit("xin-1", world.SavingsId, today.AddDays(-8), 300m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("xout-1", world.CheckingId, today.AddDays(-8), -300m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"));

        var review = await world.Review();
        var finding = Assert.Single(review.IncomeReview.MissingRecurring);
        Assert.Equal("Income", finding.FindingType);
        Assert.Equal("acme", finding.FindingKey);
        Assert.Equal(2400m, finding.TypicalAmount);
        Assert.Equal(3, finding.OccurrenceCount);
        Assert.Equal(world.CheckingId, finding.SuggestedCreate.DepositAccountId);
        Assert.Equal(2400m, finding.SuggestedCreate.Amount);
        Assert.Equal(3, finding.Occurrences.Count);
        Assert.True(review.MissingIncomeCount >= 1);
        Assert.Equal(review.IncomeReview.MissingRecurring.Count + review.IncomeReview.Drift.Count + review.IncomeReview.Stale.Count, review.IncomeReviewCount);

        var created = await world.Client.PostAsJsonAsync("/api/v1/incomes", finding.SuggestedCreate);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task IncomeReview_CoveredPaychecks_AreNotMissing_AndDriftWhenAmountChanges()
    {
        await using var world = await World.Start("income-drift");
        var today = UtcToday();
        var income = await world.Income("Acme Salary", 2000m, today.AddDays(-80), world.CheckingId);
        await world.Ingest(
            Deposit("pay-1", world.CheckingId, today.AddDays(-62), 2500m, "PAYROLL ACME SALARY", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-2", world.CheckingId, today.AddDays(-31), 2500m, "PAYROLL ACME SALARY", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-3", world.CheckingId, today.AddDays(-1), 2500m, "PAYROLL ACME SALARY", "Acme", "INCOME", "INCOME_SALARY"));

        var review = await world.Review();
        Assert.Empty(review.IncomeReview.MissingRecurring);
        var drift = Assert.Single(review.IncomeReview.Drift, row => row.IncomeId == income.Id);
        Assert.Equal("IncomeDrift", drift.FindingType);
        Assert.Equal(income.Id.ToString(), drift.FindingKey);
        Assert.Equal(2000m, drift.BudgetedAmount);
        Assert.Equal(2500m, drift.ActualAmount);
        Assert.Equal(500m, drift.Delta);
        Assert.True(drift.PercentChange >= 15m);
        Assert.Equal(2500m, drift.SuggestedUpdate.Amount);

        var updated = await world.Client.PutAsJsonAsync($"/api/v1/incomes/{income.Id}", drift.SuggestedUpdate);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    [Fact]
    public async Task IncomeReview_FlagsBudgetedIncomeWithNoMatchingDeposit()
    {
        await using var world = await World.Start("stale-income");
        var today = UtcToday();
        var income = await world.Income("Side Gig", 800m, today.AddDays(-80), world.CheckingId);
        await world.Ingest(
            Charge("groc", world.CheckingId, today.AddDays(-4), -40m, "SAFEWAY", "Safeway", "FOOD_AND_DRINK", null));

        var review = await world.Review();
        var stale = Assert.Single(review.IncomeReview.Stale, row => row.IncomeId == income.Id);
        Assert.Equal("IncomeStale", stale.FindingType);
        Assert.True(stale.ExpectedOccurrenceCount >= 1);
        Assert.Equal(1, review.StaleIncomeCount);
    }

    [Fact]
    public async Task TransferReview_DedupesPairedLegs_AndSuggestsBothAccounts()
    {
        await using var world = await World.Start("pair");
        var today = UtcToday();
        await world.Ingest(
            Charge("t1-out", world.CheckingId, today.AddDays(-62), -500m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t1-in", world.SavingsId, today.AddDays(-61), 500m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t2-out", world.CheckingId, today.AddDays(-31), -500m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t2-in", world.SavingsId, today.AddDays(-31), 500m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t3-out", world.CheckingId, today.AddDays(-1), -500m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t3-in", world.SavingsId, today.AddDays(-1), 500m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"));

        var review = await world.Review();
        var finding = Assert.Single(review.TransferReview.MissingRecurring);
        Assert.Equal("Transfer", finding.FindingType);
        Assert.Equal(world.CheckingId, finding.FromAccountId);
        Assert.Equal(world.SavingsId, finding.ToAccountId);
        Assert.Equal(500m, finding.TypicalAmount);
        Assert.Equal(3, finding.OccurrenceCount);
        Assert.Equal(world.CheckingId, finding.SuggestedCreate.FromAccountId);
        Assert.Equal(world.SavingsId, finding.SuggestedCreate.ToAccountId);
        Assert.DoesNotContain(review.IncomeReview.MissingRecurring, row => row.TypicalAmount == 500m);

        var created = await world.Client.PostAsJsonAsync("/api/v1/transfers", finding.SuggestedCreate);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task TransferReview_CoveredTransfers_AreNotMissing_DriftAndStaleWork()
    {
        await using var world = await World.Start("xfer-drift");
        var today = UtcToday();
        var transfer = await world.Transfer("Savings sweep", 400m, today.AddDays(-80), world.CheckingId, world.SavingsId);
        var stale = await world.Transfer("Old brokerage", 150m, today.AddDays(-80), world.CheckingId, world.SavingsId);
        await world.Ingest(
            Charge("t1-out", world.CheckingId, today.AddDays(-62), -550m, "SAVINGS SWEEP", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t1-in", world.SavingsId, today.AddDays(-62), 550m, "SAVINGS SWEEP", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t2-out", world.CheckingId, today.AddDays(-31), -550m, "SAVINGS SWEEP", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t2-in", world.SavingsId, today.AddDays(-31), 550m, "SAVINGS SWEEP", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t3-out", world.CheckingId, today.AddDays(-1), -550m, "SAVINGS SWEEP", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t3-in", world.SavingsId, today.AddDays(-1), 550m, "SAVINGS SWEEP", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"));

        var review = await world.Review();
        Assert.DoesNotContain(review.TransferReview.MissingRecurring, row => row.TypicalAmount == 550m);
        var drift = Assert.Single(review.TransferReview.Drift, row => row.TransferId == transfer.Id);
        Assert.Equal("TransferDrift", drift.FindingType);
        Assert.Equal(400m, drift.BudgetedAmount);
        Assert.Equal(550m, drift.ActualAmount);
        Assert.Equal(150m, drift.Delta);
        Assert.Contains(review.TransferReview.Stale, row => row.TransferId == stale.Id);
        Assert.DoesNotContain(review.TransferReview.Stale, row => row.TransferId == transfer.Id);
    }

    [Fact]
    public async Task IncomeAndTransferFindings_CanBeDismissedByFindingKey()
    {
        await using var world = await World.Start("dismiss-it");
        var today = UtcToday();
        var income = await world.Income("Missing Pay", 900m, today.AddDays(-80), world.CheckingId);
        await world.Ingest(
            Deposit("pay-1", world.CheckingId, today.AddDays(-62), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-2", world.CheckingId, today.AddDays(-31), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Deposit("pay-3", world.CheckingId, today.AddDays(-1), 2400m, "PAYROLL ACME", "Acme", "INCOME", "INCOME_SALARY"),
            Charge("t1-out", world.CheckingId, today.AddDays(-62), -200m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t1-in", world.SavingsId, today.AddDays(-62), 200m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t2-out", world.CheckingId, today.AddDays(-31), -200m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t2-in", world.SavingsId, today.AddDays(-31), 200m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Charge("t3-out", world.CheckingId, today.AddDays(-1), -200m, "TRANSFER TO SAVINGS", null, "TRANSFER_OUT", "TRANSFER_OUT_ACCOUNT_TRANSFER"),
            Deposit("t3-in", world.SavingsId, today.AddDays(-1), 200m, "TRANSFER FROM CHECKING", null, "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"));

        var before = await world.Review();
        var missingIncome = Assert.Single(before.IncomeReview.MissingRecurring);
        var missingTransfer = Assert.Single(before.TransferReview.MissingRecurring);
        Assert.Contains(before.IncomeReview.Stale, row => row.IncomeId == income.Id);

        Assert.Equal(HttpStatusCode.Created, (await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = missingIncome.FindingType,
            targetKey = missingIncome.FindingKey
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = missingTransfer.FindingType,
            targetKey = missingTransfer.FindingKey
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "IncomeStale",
            targetKey = income.Id.ToString(),
            incomeId = income.Id
        })).StatusCode);

        var hidden = await world.Review();
        Assert.Empty(hidden.IncomeReview.MissingRecurring);
        Assert.Empty(hidden.TransferReview.MissingRecurring);
        Assert.DoesNotContain(hidden.IncomeReview.Stale, row => row.IncomeId == income.Id);
        Assert.True(hidden.SuppressedDismissalCount >= 3);

        var shown = await world.Review("?includeDismissed=true");
        Assert.True(Assert.Single(shown.IncomeReview.MissingRecurring).Dismissed);
        Assert.True(Assert.Single(shown.TransferReview.MissingRecurring).Dismissed);
    }

    [Fact]
    public async Task ExistingExpenseFields_StayPresent_WhenIncomeAndTransferSectionsAreAdded()
    {
        await using var world = await World.Start("compat");
        var today = UtcToday();
        await world.Ingest(
            Charge("nf-1", world.CheckingId, today.AddDays(-62), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT", null),
            Charge("nf-2", world.CheckingId, today.AddDays(-31), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT", null),
            Charge("nf-3", world.CheckingId, today.AddDays(-1), -15.99m, "NETFLIX.COM", "Netflix", "ENTERTAINMENT", null));

        var json = await world.Client.GetStringAsync("/api/v1/spend-review");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("missingRecurring", out _));
        Assert.True(root.TryGetProperty("unbudgetedCategories", out _));
        Assert.True(root.TryGetProperty("budgetDrift", out _));
        Assert.True(root.TryGetProperty("findingCount", out _));
        Assert.True(root.TryGetProperty("incomeReview", out var income));
        Assert.True(income.TryGetProperty("missingRecurring", out _));
        Assert.True(income.TryGetProperty("drift", out _));
        Assert.True(income.TryGetProperty("stale", out _));
        Assert.True(root.TryGetProperty("transferReview", out var transfer));
        Assert.True(transfer.TryGetProperty("missingRecurring", out _));
        Assert.True(root.TryGetProperty("incomeReviewCount", out _));
        Assert.True(root.TryGetProperty("transferReviewCount", out _));

        var review = JsonSerializer.Deserialize<SpendReviewResult>(json, ApiTestUsers.Json)!;
        Assert.Single(review.MissingRecurring);
        Assert.Equal(1, review.FindingCount);
    }

    [Fact]
    public async Task TransferReview_DoesNotPairOppositeRetailCardPurchaseAndRefund()
    {
        await using var world = await World.Start("retail-pair");
        var today = UtcToday();
        var amex = await world.Card("AMEX Blue");
        var rh = await world.Card("RH Gold");
        await world.Ingest(
            Charge("harmons", amex, today.AddDays(-4), -42.18m, "HARMONS GROCERY", "Harmons",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_GROCERIES"),
            Deposit("amazon-ref", rh, today.AddDays(-3), 42.18m, "AMAZON REFUND", "Amazon",
                "GENERAL_MERCHANDISE", "GENERAL_MERCHANDISE_ONLINE_MARKETPLACES"),
            Charge("tesla-sc", rh, today.AddDays(-2), -18.40m, "TESLA SUPERCHARGER", "Tesla",
                "TRANSPORTATION", "TRANSPORTATION_GAS"),
            Deposit("amex-credit", amex, today.AddDays(-1), 18.40m, "STATEMENT CREDIT", null,
                "GENERAL_MERCHANDISE", null));

        var review = await world.Review();
        Assert.Empty(review.TransferReview.MissingRecurring);
        Assert.DoesNotContain(review.TransferReview.MissingRecurring, row => row.TypicalAmount is 42.18m or 18.40m);
        Assert.DoesNotContain(review.TransferReview.Drift, row => row.ActualAmount is 42.18m or 18.40m);
    }

    [Fact]
    public async Task TransferReview_CardMedicalPurchaseAndHsaReimbursement_AreNotATransfer()
    {
        await using var world = await World.Start("medical-hsa");
        var today = UtcToday();
        var rh = await world.Card("RH Gold");
        var rows = new List<object>();
        for (var i = 0; i < 4; i++)
        {
            var paid = today.AddDays(-3 - 91 * i);
            rows.Add(Charge($"nm-{i}", rh, paid, -549m, "NATIVE MEDICINE", "Native Medicine",
                "MEDICAL", "MEDICAL_PRIMARY_CARE"));
            rows.Add(Deposit($"hsa-{i}", world.CheckingId, paid.AddDays(2), 549m, "HSA REIMBURSEMENT", null,
                "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"));
        }
        await world.Ingest(rows.ToArray());

        var review = await world.Review("?days=365");
        Assert.DoesNotContain(review.TransferReview.MissingRecurring, row =>
            row.FromAccountId == rh
            || row.DisplayName.Contains("Native", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(review.TransferReview.Drift, row =>
            row.Occurrences.Any(o => o.Name == "NATIVE MEDICINE"));
        Assert.Contains(review.MissingRecurring, row => row.MerchantKey.Contains("native medicine"));
    }

    [Fact]
    public async Task TransferReview_NachoDaddyAndWireless_AreNotMissingTransfers()
    {
        await using var world = await World.Start("nacho-wireless");
        var today = UtcToday();
        var amex = await world.Card("AMEX Gold");
        await world.Ingest(
            Charge("nacho-1", amex, today.AddDays(-32), -28.40m, "Nacho Daddy", "Nacho Daddy",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("nacho-2", amex, today.AddDays(-2), -31.10m, "Nacho Daddy", "Nacho Daddy",
                "FOOD_AND_DRINK", "FOOD_AND_DRINK_RESTAURANT"),
            Charge("wifi-1", world.CheckingId, today.AddDays(-31), -85.00m, "Wireless", "Wireless",
                "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_TELEPHONE"),
            Charge("wifi-2", world.CheckingId, today.AddDays(-1), -85.00m, "Wireless", "Wireless",
                "RENT_AND_UTILITIES", "RENT_AND_UTILITIES_TELEPHONE"));

        var review = await world.Review();
        Assert.DoesNotContain(review.TransferReview.MissingRecurring, row =>
            row.DisplayName.Contains("Nacho", StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains("Wireless", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(review.TransferReview.MissingRecurring);
    }

    [Fact]
    public async Task TransferReview_UnstableTwoVenmoAmounts_AreNotMissingRecurring()
    {
        await using var world = await World.Start("venmo-unstable");
        var today = UtcToday();
        await world.Ingest(
            Deposit("venmo-1", world.CheckingId, today.AddDays(-32), 300.55m, "VENMO CASHOUT", "Venmo",
                "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"),
            Deposit("venmo-2", world.CheckingId, today.AddDays(-2), 940.00m, "VENMO CASHOUT", "Venmo",
                "TRANSFER_IN", "TRANSFER_IN_ACCOUNT_TRANSFER"));

        var review = await world.Review();
        Assert.DoesNotContain(review.TransferReview.MissingRecurring, row =>
            row.DisplayName.Contains("Venmo", StringComparison.OrdinalIgnoreCase)
            || row.TypicalAmount is 300.55m or 940.00m);
    }

    [Fact]
    public async Task IncomeReview_MicroInterest_IsNotMissingRecurring()
    {
        await using var world = await World.Start("micro-interest");
        var today = UtcToday();
        await world.Ingest(
            Deposit("int-1", world.SavingsId, today.AddDays(-62), 0.08m, "INTEREST", "Interest",
                "INCOME", "INCOME_INTEREST_EARNED"),
            Deposit("int-2", world.SavingsId, today.AddDays(-31), 0.08m, "INTEREST", "Interest",
                "INCOME", "INCOME_INTEREST_EARNED"),
            Deposit("int-3", world.SavingsId, today.AddDays(-1), 0.08m, "INTEREST", "Interest",
                "INCOME", "INCOME_INTEREST_EARNED"));

        var review = await world.Review();
        Assert.DoesNotContain(review.IncomeReview.MissingRecurring, row =>
            row.TypicalAmount < 10m
            || row.DisplayName.Contains("Interest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task IncomeReview_BudgetedCreditAndReimbursement_AreNotStale()
    {
        await using var world = await World.Start("stale-credit");
        var today = UtcToday();
        var card = await world.Card("Disney Card");
        var hulu = await world.Income("Hulu Disney Bundle Refund", 10m, today.AddDays(-80), world.CheckingId);
        var gma = await world.Income("GMA Nursing Center", 544m, today.AddDays(-80), world.CheckingId);
        await world.Ingest(
            Deposit("disney-1", card, today.AddDays(-62), 10m, "$120 Disney Streaming Credit", null,
                "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES"),
            Deposit("disney-2", card, today.AddDays(-32), 10m, "$120 Disney Streaming Credit", null,
                "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES"),
            Deposit("disney-3", card, today.AddDays(-2), 10m, "$120 Disney Streaming Credit", null,
                "ENTERTAINMENT", "ENTERTAINMENT_TV_AND_MOVIES"),
            Deposit("hsa-1", world.CheckingId, today.AddDays(-60), 549m, "HSA REIMBURSEMENT", null,
                "TRANSFER_IN", "TRANSFER_IN_OTHER_TRANSFER_IN"),
            Deposit("hsa-2", world.CheckingId, today.AddDays(-45), 1500m, "HSA REIMBURSEMENT", null,
                "TRANSFER_IN", "TRANSFER_IN_OTHER_TRANSFER_IN"),
            Deposit("hsa-3", world.CheckingId, today.AddDays(-30), 1241m, "HSA REIMBURSEMENT", null,
                "TRANSFER_IN", "TRANSFER_IN_OTHER_TRANSFER_IN"),
            Deposit("hsa-4", world.CheckingId, today.AddDays(-5), 549m, "HSA REIMBURSEMENT", null,
                "TRANSFER_IN", "TRANSFER_IN_OTHER_TRANSFER_IN"));

        var review = await world.Review();
        Assert.DoesNotContain(review.IncomeReview.Stale, row => row.IncomeId == hulu.Id);
        Assert.DoesNotContain(review.IncomeReview.Stale, row => row.IncomeId == gma.Id);
        Assert.DoesNotContain(review.IncomeReview.MissingRecurring, row =>
            row.DisplayName.Contains("Disney", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Onboarding_DocumentsIncomeAndTransferReview()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);
        var json = await client.GetStringAsync("/api/v1/docs");
        Assert.Contains("incomeReview", json);
        Assert.Contains("transferReview", json);
        Assert.Contains("2026-12-21.3", json);
        var markdown = await client.GetStringAsync("/api/v1/onboarding?format=markdown");
        Assert.Contains("incomeReview", markdown);
        Assert.Contains("transferReview", markdown);
    }

    private static DateOnly UtcToday() => DateOnly.FromDateTime(DateTime.UtcNow);

    private static object Charge(
        string id, int accountId, DateOnly date, decimal amount, string name, string? merchant, string? category, string? detailed) => new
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

    private static object Deposit(
        string id, int accountId, DateOnly date, decimal amount, string name, string? merchant, string? category, string? detailed) =>
        Charge(id, accountId, date, amount, name, merchant, category, detailed);

    private sealed class World : IAsyncDisposable
    {
        public required BudgetApiFactory Factory { get; init; }
        public required HttpClient Client { get; init; }
        public int CheckingId { get; init; }
        public int SavingsId { get; init; }
        public int ExpenseCategoryId { get; init; }
        public int IncomeCategoryId { get; init; }

        public static async Task<World> Start(string suffix)
        {
            var factory = new BudgetApiFactory();
            var user = await ApiTestUsers.SeedAsync(factory, "it-review-" + suffix);
            var client = ApiTestUsers.Client(factory, user.ApiKey);
            var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Checking",
                name = "Checking",
                balance = 3000
            });
            var savings = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Savings",
                name = "Savings",
                balance = 800
            });
            var expenseCategory = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
            {
                name = "Household",
                type = "Flexible"
            });
            var incomeCategory = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
            {
                name = "Pay",
                type = "Income"
            });
            return new World
            {
                Factory = factory,
                Client = client,
                CheckingId = checking.Id,
                SavingsId = savings.Id,
                ExpenseCategoryId = expenseCategory.Id,
                IncomeCategoryId = incomeCategory.Id
            };
        }

        public async Task Ingest(params object[] transactions)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new { transactions });
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
        }

        public async Task<int> Card(string name)
        {
            var card = await ApiTestUsers.PostAsync<AccountResponse>(Client, "/api/v1/accounts", new
            {
                type = "CreditCard",
                name,
                currentBalance = 200,
                creditLimit = 5000
            });
            return card.Id;
        }

        public Task<RecurringItemResponse> Income(string name, decimal amount, DateOnly start, int accountId) =>
            ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/incomes", new
            {
                name,
                amount,
                startDate = start.ToString("yyyy-MM-dd"),
                frequency = "Monthly",
                categoryId = IncomeCategoryId,
                depositAccountId = accountId
            });

        public Task<RecurringItemResponse> Transfer(string name, decimal amount, DateOnly start, int from, int to) =>
            ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/transfers", new
            {
                name,
                amount,
                startDate = start.ToString("yyyy-MM-dd"),
                frequency = "Monthly",
                categoryId = ExpenseCategoryId,
                fromAccountId = from,
                toAccountId = to
            });

        public async Task<SpendReviewResult> Review(string query = "")
        {
            var response = await Client.GetAsync("/api/v1/spend-review" + query);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<SpendReviewResult>(text, ApiTestUsers.Json)!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }
}
