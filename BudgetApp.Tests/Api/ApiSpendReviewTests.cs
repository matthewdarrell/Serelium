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
    public async Task Review_RejectsLookbackOutsideThirtyToThreeSixtyFive()
    {
        await using var world = await World.Start("lookback");
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?lookbackDays=10")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await world.Client.GetAsync("/api/v1/spend-review?lookbackDays=400")).StatusCode);
        var ok = await world.Review();
        Assert.Equal(90, ok.LookbackDays);
        Assert.Equal(100m, ok.UnbudgetedCategoryMinMonthly);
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

    private static object Charge(
        string id,
        int accountId,
        DateOnly date,
        decimal amount,
        string name,
        string? merchant,
        string category) => new
    {
        providerTxnId = id,
        providerAccountId = "prov",
        accountId,
        date = date.ToString("yyyy-MM-dd"),
        amount,
        name,
        merchantName = merchant,
        categoryPrimary = category,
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
            string? alias = null)
        {
            return await ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/expenses", new
            {
                name,
                amount,
                startDate = start.ToString("yyyy-MM-dd"),
                frequency = "Monthly",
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
