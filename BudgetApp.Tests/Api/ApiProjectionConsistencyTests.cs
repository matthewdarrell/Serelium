using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

/// <summary>
/// GET /projections/summaries and the day-by-day rows used to disagree by the net of every
/// occurrence dated in the past week: the rows started a week back with today's stored balance
/// and applied that week again. Both must now read the same ledger.
/// </summary>
public class ApiProjectionConsistencyTests
{
    private const int DaysAhead = 365;

    [Fact]
    public async Task BillPaidThreeDaysAgo_SummaryAndRowsAgreeToTheCent()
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
        await PostExpense(client, category.Id, checking.Id, "Already paid", 559.22m, today.AddDays(-3), "Monthly");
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

        var summaries = await Get<Dictionary<int, AccountProjectionSummary>>(client, $"/api/v1/projections/summaries?daysAhead={DaysAhead}");
        var rows = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/accounts/{checking.Id}?daysAhead={DaysAhead}");
        var allRows = await Get<List<ProjectionItem>>(client, $"/api/v1/projections/accounts?daysAhead={DaysAhead}");
        var balance = await Get<ProjectedBalanceResponse>(client, $"/api/v1/projections/accounts/{checking.Id}/balance?date={today.AddDays(DaysAhead):yyyy-MM-dd}");
        var overdraft = await Get<OverdraftResponse>(client, $"/api/v1/projections/accounts/{checking.Id}/overdraft?daysAhead={DaysAhead}");
        var summary = summaries[checking.Id];

        Assert.Equal("Initial", rows[0].Type);
        Assert.Equal(today, rows[0].Date.Date);
        Assert.Equal(4438.60m, rows[0].RunningBalance);
        Assert.All(rows, row => Assert.True(row.Date.Date >= today));
        Assert.Equal(
            rows.Select(row => (row.Date, row.Amount, row.RunningBalance)),
            allRows.Where(row => row.AccountName == "Chase Checking").Select(row => (row.Date, row.Amount, row.RunningBalance)));

        var bigBill = rows.Single(row => row.Description == "Big bill");
        Assert.Equal(-561.40m, bigBill.RunningBalance);
        Assert.Equal(bigBill.Date, summary.FirstOverdraftDate);
        Assert.Equal(bigBill.RunningBalance, summary.FirstOverdraftAmount);
        Assert.Equal(rows.Min(row => row.RunningBalance), summary.WorstOverdraftAmount);
        Assert.Equal(rows[^1].RunningBalance, summary.ProjectedBalance);
        Assert.Equal(summary.ProjectedBalance, balance.Balance);
        Assert.True(overdraft.WillOverdraft);
        Assert.Equal(summary.FirstOverdraftDate, overdraft.NextOverdraftDate);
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
}
