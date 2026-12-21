using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

/// <summary>
/// Every projection endpoint reads one ledger. A bill from the past week that is not skipped
/// and not bank-matched has not posted yet, so it is a past-due row applied on today:
/// summaries, rows, balance, overdraft, the forecast, and cash flow all count it.
/// </summary>
public class ApiProjectionConsistencyTests
{
    private const int DaysAhead = 365;

    [Fact]
    public async Task UnmatchedBillFromThreeDaysAgo_IsPastDueOnToday_AndEveryEndpointAgreesToTheCent()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "projection-ledger");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var today = DateTime.UtcNow.Date;

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Bills", type = "Fixed" });
        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Chase Checking",
            balance = 4438.60m
        });
        await PostExpense(client, category.Id, checking.Id, "Late bill", 559.22m, today.AddDays(-3), "");
        await PostExpense(client, category.Id, checking.Id, "Big bill", 5000m, today.AddDays(10), "");
        await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/incomes", new
        {
            name = "Bonus",
            amount = 8000m,
            startDate = today.AddDays(20).ToString("yyyy-MM-dd"),
            frequency = "",
            categoryId = category.Id,
            depositAccountId = checking.Id
        });

        var rows = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/accounts/{checking.Id}?daysAhead={DaysAhead}");

        Assert.Equal("Initial", rows[0].Type);
        Assert.Equal(today, rows[0].Date.Date);
        Assert.Equal(4438.60m, rows[0].RunningBalance);
        var late = rows[1];
        Assert.Equal("Late bill", late.Description);
        Assert.True(late.IsPastDue);
        Assert.Equal(today.AddDays(-3), late.Date.Date);
        Assert.Equal(today, late.EffectiveDate.Date);
        Assert.Equal(3879.38m, late.RunningBalance);

        var bigBill = rows.Single(row => row.Description == "Big bill");
        Assert.Equal(-1120.62m, bigBill.RunningBalance);
        Assert.Equal(6879.38m, rows[^1].RunningBalance);

        await AssertEndpointsAgree(client, checking.Id, "Chase Checking", today);
    }

    [Fact]
    public async Task AppliedMatch_DropsThePastDueBill_AndUndoBringsItBack()
    {
        await using var world = await MatchWorld.Start("projection-applied");
        var day = world.Today.AddDays(-2);
        await world.Expense("Spotify", 11.99m, day);
        await world.Ingest("spot-1", day, -11.99m, "SPOTIFY USA", null);

        Assert.True(await world.PastDue("Spotify"));
        var run = await world.Match(day);
        var applied = Assert.Single(run.Applied);
        Assert.False(await world.PastDue("Spotify"));
        await AssertEndpointsAgree(world.Client, world.AccountId, "Checking", world.Today);

        await world.Post($"/api/v1/matches/{applied.MatchId}/undo");
        Assert.True(await world.PastDue("Spotify"));
        await AssertEndpointsAgree(world.Client, world.AccountId, "Checking", world.Today);
    }

    [Fact]
    public async Task ProposedMatch_IsAlreadyInTheBalance_AndRejectingItReturnsTheBillToTheBuffer()
    {
        await using var world = await MatchWorld.Start("projection-proposed");
        var day = world.Today.AddDays(-1);
        await world.Expense("Rent", 1500m, day);
        await world.Ingest("rent-1", day, -1500m, "ACH DEBIT 998877", "CORNER PROPERTY");

        var run = await world.Match(day);
        var proposal = Assert.Single(run.Proposed);
        Assert.False(await world.PastDue("Rent"));
        Assert.Equal(5000m, await world.Summary());
        await AssertEndpointsAgree(world.Client, world.AccountId, "Checking", world.Today);

        await world.Post($"/api/v1/matches/{proposal.MatchId}/reject");
        Assert.True(await world.PastDue("Rent"));
        Assert.Equal(3500m, await world.Summary());
        await AssertEndpointsAgree(world.Client, world.AccountId, "Checking", world.Today);
    }

    private static async Task AssertEndpointsAgree(HttpClient client, int accountId, string accountName, DateTime today)
    {
        var summaries = await Get<Dictionary<int, AccountProjectionSummary>>(client, $"/api/v1/projections/summaries?daysAhead={DaysAhead}");
        var rows = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/accounts/{accountId}?daysAhead={DaysAhead}");
        var allRows = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/accounts?daysAhead={DaysAhead}");
        var balance = await Get<ProjectedBalanceResponse>(client, $"/api/v1/projections/accounts/{accountId}/balance?date={today.AddDays(DaysAhead):yyyy-MM-dd}");
        var overdraft = await Get<OverdraftResponse>(client, $"/api/v1/projections/accounts/{accountId}/overdraft?daysAhead={DaysAhead}");
        var forecast = await Get<Forecast>(client, $"/api/v1/forecast/overdrafts?daysAhead={DaysAhead}");
        var cashFlow = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/cash-flow?daysAhead={DaysAhead}");
        var summary = summaries[accountId];
        var forecastRow = forecast.Accounts.Single(a => a.AccountId == accountId);

        Assert.All(rows, row => Assert.True(row.EffectiveDate.Date >= today));
        Assert.All(rows, row => Assert.Equal(row.Date.Date < today, row.IsPastDue));
        Assert.Equal(
            rows.Select(row => (row.Date, row.EffectiveDate, row.IsPastDue, row.Amount, row.RunningBalance)),
            allRows.Where(row => row.AccountName == accountName).Select(row => (row.Date, row.EffectiveDate, row.IsPastDue, row.Amount, row.RunningBalance)));
        Assert.Equal(
            rows.Where(row => row.Type != "Initial").Select(row => (row.Date, row.IsPastDue, row.Amount)),
            cashFlow.Where(row => row.AccountName == accountName).Select(row => (row.Date, row.IsPastDue, row.Amount)));
        Assert.Equal(rows[0].RunningBalance + cashFlow.Sum(row => row.Amount), cashFlow.Count == 0 ? rows[0].RunningBalance : cashFlow[^1].RunningBalance);

        var negative = rows.Where(row => row.RunningBalance < 0).ToList();
        Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
        Assert.Equal(summary.ProjectedBalance, balance.Balance);
        Assert.Equal(summary.ProjectedBalance, forecastRow.ProjectedBalance);
        Assert.Equal(negative.Count > 0, summary.WillOverdraft);
        Assert.Equal(negative.FirstOrDefault()?.EffectiveDate, summary.FirstOverdraftDate);
        Assert.Equal(negative.FirstOrDefault()?.RunningBalance, summary.FirstOverdraftAmount);
        Assert.Equal(negative.Count > 0 ? negative.Min(row => row.RunningBalance) : null, summary.WorstOverdraftAmount);
        Assert.Equal(summary.WillOverdraft, overdraft.WillOverdraft);
        Assert.Equal(summary.FirstOverdraftDate, overdraft.NextOverdraftDate);
        Assert.Equal(summary.WillOverdraft, forecastRow.WillOverdraft);
        Assert.Equal(summary.FirstOverdraftDate, forecastRow.FirstOverdraftDate);
        Assert.Equal(summary.FirstOverdraftAmount, forecastRow.FirstOverdraftAmount);
        Assert.Equal(summary.WorstOverdraftAmount, forecastRow.WorstOverdraftAmount);
    }

    private static async Task PostExpense(HttpClient client, int categoryId, int accountId, string name, decimal amount, DateTime start, string frequency) =>
        await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name,
            amount,
            startDate = start.ToString("yyyy-MM-dd"),
            frequency,
            categoryId,
            paymentAccountId = accountId
        });

    private static async Task<T> Get<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} GET {url}: {text}");
        var value = JsonSerializer.Deserialize<T>(text, ApiTestUsers.Json);
        Assert.NotNull(value);
        return value!;
    }

    private sealed class Forecast
    {
        public List<ForecastAccount> Accounts { get; set; } = [];
    }

    private sealed class ForecastAccount
    {
        public int AccountId { get; set; }
        public bool WillOverdraft { get; set; }
        public DateTime? FirstOverdraftDate { get; set; }
        public decimal? FirstOverdraftAmount { get; set; }
        public decimal? WorstOverdraftAmount { get; set; }
        public decimal ProjectedBalance { get; set; }
    }

    private sealed class MatchWorld : IAsyncDisposable
    {
        private BudgetApiFactory Factory { get; } = new();
        public HttpClient Client { get; private set; } = null!;
        public int CategoryId { get; private set; }
        public int AccountId { get; private set; }
        public DateTime Today { get; } = DateTime.UtcNow.Date;

        public static async Task<MatchWorld> Start(string name)
        {
            var world = new MatchWorld();
            var user = await ApiTestUsers.SeedAsync(world.Factory, name);
            world.Client = ApiTestUsers.Client(world.Factory, user.ApiKey);
            world.CategoryId = (await ApiTestUsers.PostAsync<CategoryResponse>(
                world.Client, "/api/v1/categories", new { name = "Bills", type = "Fixed" })).Id;
            world.AccountId = (await ApiTestUsers.PostAsync<AccountResponse>(
                world.Client, "/api/v1/accounts", new { type = "Checking", name = "Checking", balance = 5000 })).Id;
            return world;
        }

        public Task Expense(string name, decimal amount, DateTime day) =>
            ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/expenses", new
            {
                name,
                amount,
                startDate = day.ToString("yyyy-MM-dd"),
                frequency = "",
                categoryId = CategoryId,
                paymentAccountId = AccountId,
                amountPolicy = "Fixed"
            });

        public async Task Ingest(string id, DateTime day, decimal amount, string name, string? merchant)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new
            {
                transactions = new[]
                {
                    new
                    {
                        providerTxnId = id,
                        providerAccountId = "acct-1",
                        accountId = (int?)AccountId,
                        date = day.ToString("yyyy-MM-dd"),
                        amount,
                        name,
                        merchantName = merchant,
                        pending = false
                    }
                }
            });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public async Task<MatchRunResult> Match(DateTime day)
        {
            var response = await Client.PostAsync(
                $"/api/v1/bank-transactions/match?dryRun=false&from={day.AddDays(-1):yyyy-MM-dd}&to={day:yyyy-MM-dd}", null);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, text);
            return JsonSerializer.Deserialize<MatchRunResult>(text, ApiTestUsers.Json)!;
        }

        public async Task Post(string url)
        {
            var response = await Client.PostAsync(url, null);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public async Task<bool> PastDue(string name)
        {
            var rows = await Get<List<ProjectionItem>>(Client, $"/api/v1/projections/accounts/{AccountId}?daysAhead={DaysAhead}");
            return rows.Any(row => row.Description == name && row.IsPastDue);
        }

        public async Task<decimal> Summary() =>
            (await Get<Dictionary<int, AccountProjectionSummary>>(Client, $"/api/v1/projections/summaries?daysAhead={DaysAhead}"))[AccountId].ProjectedBalance;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }
}
