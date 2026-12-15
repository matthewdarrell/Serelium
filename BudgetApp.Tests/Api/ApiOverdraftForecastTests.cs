using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Interfaces;
using BudgetApp.Web.Api.V1;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiOverdraftForecastTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task MissingKey_IsUnauthorized()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var response = await client.GetAsync("/api/v1/forecast/overdrafts");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OpenApi_ListsTheOverdraftForecastWithoutAKey()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var json = await client.GetStringAsync("/api/v1/openapi.json");

        Assert.Contains("/api/v1/forecast/overdrafts", json);
        Assert.Contains("GetOverdraftForecast", json);
    }

    [Fact]
    public async Task OtherWorkspaceAccounts_NeverAppear()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "forecast-alice");
        var bob = await ApiTestUsers.SeedAsync(factory, "forecast-bob");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(aliceClient, "/api/v1/categories", new { name = "Bills", type = "Fixed" });
        var checking = await CreateChecking(aliceClient, "Alice Checking", 100);
        await CreateOneTimeExpense(aliceClient, category.Id, checking.Id, 500, DaysFromToday(5));

        var aliceForecast = await GetForecast(aliceClient, 30);
        var bobForecast = await GetForecast(bobClient, 30);

        Assert.Contains(aliceForecast.Accounts, row => row.AccountId == checking.Id);
        Assert.Empty(bobForecast.Accounts);
        Assert.Equal(0, bobForecast.AtRiskCount);
        Assert.DoesNotContain(bobForecast.Accounts, row => row.AccountId == checking.Id || row.Name == "Alice Checking");
    }

    [Fact]
    public async Task CheckingExpense_InsideTheWindow_IsOverdraftOnThatDate()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-checking");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Bills", type = "Fixed" });
        var checking = await CreateChecking(client, "Bills Checking", 100);
        var due = DaysFromToday(5);
        await CreateOneTimeExpense(client, category.Id, checking.Id, 500, due);

        var forecast = await GetForecast(client, 30);
        var summaries = await LoadSummariesAsync(factory, user, 30);

        AssertMatchesService(forecast, summaries);
        var row = Assert.Single(forecast.Accounts);
        Assert.Equal(checking.Id, row.AccountId);
        Assert.Equal("Checking", row.Type);
        Assert.Equal(100, row.CurrentBalance);
        Assert.Null(row.CreditLimit);
        Assert.Null(row.AvailableCredit);
        Assert.True(row.Tracked);
        Assert.True(row.WillOverdraft);
        Assert.Equal(ForecastRiskKind.Overdraft, row.RiskKind);
        Assert.Equal(due, row.FirstOverdraftDate?.Date);
        Assert.Equal(-400m, row.FirstOverdraftAmount);
        Assert.Equal(summaries[checking.Id].FirstOverdraftDate?.Date, row.FirstOverdraftDate?.Date);
        Assert.Equal(summaries[checking.Id].FirstOverdraftAmount, row.FirstOverdraftAmount);
        Assert.Equal(summaries[checking.Id].ProjectedBalance, row.ProjectedBalance);
        Assert.Equal(1, forecast.AtRiskCount);
    }

    [Fact]
    public async Task CreditCardCharge_PastTheLimit_IsOverLimit()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-card");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Card", type = "Flexible" });
        var card = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 5000,
            currentBalance = 4500,
            statementBalance = 4500
        });
        var due = DaysFromToday(5);
        await CreateOneTimeExpense(client, category.Id, card.Id, 1000, due);

        var forecast = await GetForecast(client, 30);
        var summaries = await LoadSummariesAsync(factory, user, 30);

        AssertMatchesService(forecast, summaries);
        var row = Assert.Single(forecast.Accounts);
        Assert.Equal("CreditCard", row.Type);
        Assert.Equal(4500, row.CurrentBalance);
        Assert.Equal(5000, row.CreditLimit);
        Assert.Equal(500, row.AvailableCredit);
        Assert.True(row.Tracked);
        Assert.True(row.WillOverdraft);
        Assert.Equal(ForecastRiskKind.OverLimit, row.RiskKind);
        Assert.Equal(due, row.FirstOverdraftDate?.Date);
        Assert.Equal(-500m, row.FirstOverdraftAmount);
        Assert.Equal(summaries[card.Id].WorstOverdraftAmount, row.WorstOverdraftAmount);
        Assert.Equal(summaries[card.Id].ProjectedBalance, row.ProjectedBalance);
    }

    [Fact]
    public async Task CreditCardWithoutLimit_IsUntrackedAndNeverFlagged()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-nolimit");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Charge", type = "Flexible" });
        var card = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Charge Card",
            currentBalance = 4500,
            statementBalance = 4500
        });
        await CreateOneTimeExpense(client, category.Id, card.Id, 1000, DaysFromToday(5));

        var forecast = await GetForecast(client, 30);
        var summaries = await LoadSummariesAsync(factory, user, 30);
        var onlyRisk = await GetForecast(client, 30, atRiskOnly: true);

        AssertMatchesService(forecast, summaries);
        var row = Assert.Single(forecast.Accounts);
        Assert.False(row.Tracked);
        Assert.False(row.WillOverdraft);
        Assert.Null(row.RiskKind);
        Assert.Null(row.CreditLimit);
        Assert.Null(row.AvailableCredit);
        Assert.Equal(4500, row.CurrentBalance);
        Assert.Null(summaries[card.Id].FirstOverdraftDate);
        Assert.False(summaries[card.Id].WillOverdraft);
        Assert.Equal(0, forecast.AtRiskCount);
        Assert.Empty(onlyRisk.Accounts);
        Assert.Equal(0, onlyRisk.AtRiskCount);
    }

    [Fact]
    public async Task InactiveAccount_IsExcluded()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-inactive");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Old", type = "Fixed" });
        var closed = await CreateChecking(client, "Closed Checking", 25);
        var open = await CreateChecking(client, "Open Checking", 800);
        await CreateOneTimeExpense(client, category.Id, closed.Id, 400, DaysFromToday(3));

        var deleted = await client.DeleteAsync($"/api/v1/accounts/{closed.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var forecast = await GetForecast(client, 30);
        var summaries = await LoadSummariesAsync(factory, user, 30);

        AssertMatchesService(forecast, summaries);
        Assert.DoesNotContain(forecast.Accounts, row => row.AccountId == closed.Id);
        var row = Assert.Single(forecast.Accounts);
        Assert.Equal(open.Id, row.AccountId);
        Assert.False(row.WillOverdraft);
        Assert.Equal(0, forecast.AtRiskCount);
    }

    [Fact]
    public async Task AtRiskOnly_KeepsFlaggedAccounts_SortedByFirstOverdraftDateThenName()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-sort");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Sort", type = "Fixed" });
        var apple = await CreateChecking(client, "Apple Checking", 50);
        var mango = await CreateChecking(client, "Mango Checking", 50);
        var zebra = await CreateSavings(client, "Zebra Savings", 40);
        var alpha = await CreateSavings(client, "Alpha Savings", 5000);
        await CreateChecking(client, "Beta Checking", 5000);

        var sameDay = DaysFromToday(4);
        await CreateOneTimeExpense(client, category.Id, apple.Id, 100, sameDay);
        await CreateOneTimeExpense(client, category.Id, mango.Id, 80, sameDay);
        await CreateOneTimeExpense(client, category.Id, zebra.Id, 90, DaysFromToday(9));

        var forecast = await GetForecast(client, 30);
        var filtered = await GetForecast(client, 30, atRiskOnly: true);
        var summaries = await LoadSummariesAsync(factory, user, 30);

        AssertMatchesService(forecast, summaries);
        Assert.Equal(new[] { "Apple Checking", "Mango Checking", "Zebra Savings", "Alpha Savings", "Beta Checking" },
            forecast.Accounts.Select(row => row.Name).ToArray());
        Assert.Equal(ForecastRiskKind.Overdraft, forecast.Accounts[0].RiskKind);
        Assert.Equal(ForecastRiskKind.Overdraft, forecast.Accounts[2].RiskKind);
        Assert.Equal("Savings", forecast.Accounts[2].Type);
        Assert.Null(forecast.Accounts[3].RiskKind);

        Assert.Equal(3, forecast.AtRiskCount);
        Assert.Equal(3, filtered.AtRiskCount);
        Assert.Equal(new[] { "Apple Checking", "Mango Checking", "Zebra Savings" },
            filtered.Accounts.Select(row => row.Name).ToArray());
        Assert.DoesNotContain(filtered.Accounts, row => row.AccountId == alpha.Id);
        Assert.All(filtered.Accounts, row => Assert.True(row.WillOverdraft));
        foreach (var row in filtered.Accounts)
            Assert.Equal(summaries[row.AccountId].FirstOverdraftAmount, row.FirstOverdraftAmount);
    }

    [Fact]
    public async Task PlanOverlay_ChangesWhoIsFlagged()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-plan");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Trip", type = "Flexible" });
        var checking = await CreateChecking(client, "Everyday", 1000);
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "Trip" });

        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        await CreateOneTimeExpense(planClient, category.Id, checking.Id, 2500, DaysFromToday(4));

        var real = await GetForecast(client, 30);
        var overlay = await GetForecast(planClient, 30);
        var realSummaries = await LoadSummariesAsync(factory, user, 30);
        var planSummaries = await LoadSummariesAsync(factory, user, 30, plan.Id);

        AssertMatchesService(real, realSummaries);
        AssertMatchesService(overlay, planSummaries);
        Assert.False(real.Accounts.Single(row => row.AccountId == checking.Id).WillOverdraft);
        Assert.Equal(1000, real.Accounts.Single(row => row.AccountId == checking.Id).ProjectedBalance);

        var flagged = overlay.Accounts.Single(row => row.AccountId == checking.Id);
        Assert.True(flagged.WillOverdraft);
        Assert.Equal(ForecastRiskKind.Overdraft, flagged.RiskKind);
        Assert.Equal(-1500m, flagged.FirstOverdraftAmount);
        Assert.Equal(planSummaries[checking.Id].ProjectedBalance, flagged.ProjectedBalance);
        Assert.NotEqual(realSummaries[checking.Id].WillOverdraft, planSummaries[checking.Id].WillOverdraft);
    }

    [Fact]
    public async Task DaysAhead_DefaultsTo180_AndRejectsValuesOutside1To3650()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "forecast-horizon");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Later", type = "Fixed" });
        var checking = await CreateChecking(client, "Horizon", 100);
        var due = DaysFromToday(200);
        await CreateOneTimeExpense(client, category.Id, checking.Id, 500, due);

        foreach (var days in new[] { 0, -1, 3651 })
        {
            var rejected = await client.GetAsync($"/api/v1/forecast/overdrafts?daysAhead={days}");
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            var body = await rejected.Content.ReadAsStringAsync();
            Assert.Contains("daysAhead", body, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var days in new[] { 1, 3650 })
        {
            var accepted = await client.GetAsync($"/api/v1/forecast/overdrafts?daysAhead={days}");
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        var defaultForecast = await GetForecast(client, daysAhead: null);
        var withinDefault = await LoadSummariesAsync(factory, user, 180);
        var widened = await GetForecast(client, 365);
        var widenedSummaries = await LoadSummariesAsync(factory, user, 365);

        Assert.Equal(DateTime.UtcNow.Date, defaultForecast.AsOf.Date);
        Assert.Equal(180, defaultForecast.DaysAhead);
        AssertMatchesService(defaultForecast, withinDefault);
        Assert.False(defaultForecast.Accounts.Single().WillOverdraft);
        Assert.Equal(0, defaultForecast.AtRiskCount);

        AssertMatchesService(widened, widenedSummaries);
        var flagged = widened.Accounts.Single();
        Assert.True(flagged.WillOverdraft);
        Assert.Equal(due, flagged.FirstOverdraftDate?.Date);
        Assert.Equal(-400m, flagged.FirstOverdraftAmount);
        Assert.Equal(widenedSummaries[checking.Id].FirstOverdraftAmount, flagged.FirstOverdraftAmount);
    }

    private static async Task<AccountResponse> CreateChecking(HttpClient client, string name, decimal balance) =>
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name,
            balance
        });

    private static async Task<AccountResponse> CreateSavings(HttpClient client, string name, decimal balance) =>
        await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Savings",
            name,
            balance
        });

    private static async Task CreateOneTimeExpense(HttpClient client, int categoryId, int accountId, decimal amount, DateTime date)
    {
        await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name = $"Due {date:yyyy-MM-dd} on {accountId}",
            amount,
            startDate = date.ToString("yyyy-MM-dd"),
            categoryId,
            paymentAccountId = accountId
        });
    }

    private static async Task<OverdraftForecastResponse> GetForecast(HttpClient client, int? daysAhead, bool atRiskOnly = false)
    {
        var query = new List<string>();
        if (daysAhead is int days)
            query.Add($"daysAhead={days}");
        if (atRiskOnly)
            query.Add("atRiskOnly=true");
        var url = "/api/v1/forecast/overdrafts" + (query.Count == 0 ? "" : "?" + string.Join("&", query));
        var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} GET {url}: {text}");
        var forecast = JsonSerializer.Deserialize<OverdraftForecastResponse>(text, Json);
        Assert.NotNull(forecast);
        return forecast!;
    }

    private static async Task<Dictionary<int, AccountProjectionSummary>> LoadSummariesAsync(
        BudgetApiFactory factory,
        ApiUser user,
        int daysAhead,
        int? planId = null)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IWorkspaceContext>()
            .Set(user.WorkspaceId, user.UserId, isSystemAdmin: false, isWorkspaceOwner: true);
        if (planId is int id)
            scope.ServiceProvider.GetRequiredService<IPlanContextService>().SetActivePlan(id, "overlay");

        var projections = scope.ServiceProvider.GetRequiredService<IProjectionService>();
        return await projections.GetAllAccountProjectionSummariesAsync(daysAhead);
    }

    private static void AssertMatchesService(
        OverdraftForecastResponse forecast,
        IReadOnlyDictionary<int, AccountProjectionSummary> summaries)
    {
        Assert.Equal(summaries.Count, forecast.Accounts.Count);
        Assert.Equal(summaries.Values.Count(summary => summary.WillOverdraft), forecast.AtRiskCount);
        foreach (var row in forecast.Accounts)
        {
            Assert.True(summaries.TryGetValue(row.AccountId, out var summary));
            Assert.Equal(summary!.WillOverdraft, row.WillOverdraft);
            Assert.Equal(summary.ProjectedBalance, row.ProjectedBalance);
            Assert.Equal(summary.FirstOverdraftAmount, row.FirstOverdraftAmount);
            Assert.Equal(summary.WorstOverdraftAmount, row.WorstOverdraftAmount);
            Assert.Equal(summary.FirstOverdraftDate?.Date, row.FirstOverdraftDate?.Date);
            Assert.Equal(summary.WorstOverdraftDate?.Date, row.WorstOverdraftDate?.Date);
            if (!row.WillOverdraft)
                Assert.Null(row.RiskKind);
            else if (row.Type == "CreditCard")
                Assert.Equal(ForecastRiskKind.OverLimit, row.RiskKind);
            else
                Assert.Equal(ForecastRiskKind.Overdraft, row.RiskKind);

            if (row.Type == "Loan" || (row.Type == "CreditCard" && row.CreditLimit is null))
                Assert.False(row.Tracked);
            else
                Assert.True(row.Tracked);
        }
    }

    private static DateTime DaysFromToday(int days) => DateTime.UtcNow.Date.AddDays(days);
}
