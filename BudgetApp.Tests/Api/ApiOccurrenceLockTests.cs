using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

/// <summary>
/// POST /api/v1/projections/lock and /unlock for expense and income occurrences: amount and/or
/// dateOverride, optional accountId, and the projection rows that every endpoint reads.
/// </summary>
public class ApiOccurrenceLockTests
{
    private static readonly DateTime Today = DateTime.UtcNow.Date;

    [Fact]
    public async Task AgentLocksBillAmountAndPaymentDay_RowMoves_AndEveryEndpointAgrees()
    {
        await using var world = await LockWorld.CreateAsync("lock-move");
        var scheduled = Today.AddDays(4);
        var moved = Today.AddDays(9);
        var bill = await world.Expense("AT&T", 200m, scheduled);

        await world.PostStatus(HttpStatusCode.NoContent, "lock", new
        {
            itemType = "Expense",
            itemId = bill,
            occurrenceDate = Ymd(scheduled),
            amount = 217.77m,
            dateOverride = Ymd(moved)
        });

        var rows = await world.Rows();
        var row = Assert.Single(rows, r => r.Description == "AT&T");
        Assert.Equal(moved, row.Date.ToUniversalTime().Date);
        Assert.Equal(scheduled, row.OriginalDate!.Value.ToUniversalTime().Date);
        Assert.Equal(scheduled, row.OccurrenceDate.ToUniversalTime().Date);
        Assert.Equal(-217.77m, row.Amount);
        Assert.True(row.IsLocked);
        Assert.Equal(217.77m, row.LockedAmount);
        Assert.False(row.IsPastDue);

        var expected = 1000m - 217.77m;
        Assert.Equal(expected, rows[^1].RunningBalance);
        var summaries = await world.Client.GetFromJsonAsync<Dictionary<int, JsonElement>>(
            "/api/v1/projections/summaries?daysAhead=30", ApiTestUsers.Json);
        Assert.Equal(expected, summaries![world.CheckingId].GetProperty("projectedBalance").GetDecimal());
        var balance = await world.Client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/projections/accounts/{world.CheckingId}/balance?date={Ymd(Today.AddDays(30))}", ApiTestUsers.Json);
        Assert.Equal(expected, balance.GetProperty("balance").GetDecimal());
        var beforeMove = await world.Client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/projections/accounts/{world.CheckingId}/balance?date={Ymd(moved.AddDays(-1))}", ApiTestUsers.Json);
        Assert.Equal(1000m, beforeMove.GetProperty("balance").GetDecimal());
        var forecast = await world.Client.GetFromJsonAsync<OverdraftForecastResponse>(
            "/api/v1/forecast/overdrafts?daysAhead=30", ApiTestUsers.Json);
        Assert.Equal(expected, Assert.Single(forecast!.Accounts).ProjectedBalance);

        var expense = await world.Client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{bill}", ApiTestUsers.Json);
        Assert.Equal(200m, expense!.Amount);

        await world.PostStatus(HttpStatusCode.NoContent, "unlock", new
        {
            itemType = "Expense",
            itemId = bill,
            occurrenceDate = Ymd(scheduled)
        });
        var restored = Assert.Single(await world.Rows(), r => r.Description == "AT&T");
        Assert.Equal(scheduled, restored.Date.ToUniversalTime().Date);
        Assert.Null(restored.OriginalDate);
        Assert.Equal(-200m, restored.Amount);
        Assert.False(restored.IsLocked);
    }

    [Fact]
    public async Task AgentMovesBillIntoThePastWeek_RowIsPastDueOnToday_AndSkipByOccurrenceDateRemovesIt()
    {
        await using var world = await LockWorld.CreateAsync("lock-past");
        var scheduled = Today.AddDays(3);
        var bill = await world.Expense("Gym", 75m, scheduled);

        await world.PostStatus(HttpStatusCode.NoContent, "lock", new
        {
            itemType = "Expense",
            itemId = bill,
            occurrenceDate = Ymd(scheduled),
            dateOverride = Ymd(Today.AddDays(-3))
        });

        var row = Assert.Single(await world.Rows(), r => r.Description == "Gym");
        Assert.True(row.IsPastDue);
        Assert.Equal(Today, row.EffectiveDate.ToUniversalTime().Date);
        Assert.Equal(75m, row.LockedAmount);

        await world.PostStatus(HttpStatusCode.NoContent, "skip", new
        {
            itemType = "Expense",
            itemId = bill,
            occurrenceDate = Ymd(row.OccurrenceDate.ToUniversalTime())
        });
        Assert.DoesNotContain(await world.Rows(), r => r.Description == "Gym");

        using var scope = world.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        db.SetWorkspaceContext(world.User.WorkspaceId);
        var stored = await db.RecurringItemExceptions.SingleAsync(e => e.IsActive);
        Assert.Null(stored.AmountOverride);
        Assert.Null(stored.DateOverride);
        Assert.Null(stored.AccountId);
    }

    [Fact]
    public async Task AgentLocksPaycheckWithItsOwnAccount_AndAnotherAccountIs400()
    {
        await using var world = await LockWorld.CreateAsync("lock-income");
        var payday = Today.AddDays(2);
        var income = await world.Income("Paycheck", 2000m, payday);

        var wrong = await world.PostStatus(HttpStatusCode.BadRequest, "lock", new
        {
            itemType = "Income",
            itemId = income,
            occurrenceDate = Ymd(payday),
            accountId = world.CheckingId + 999,
            amount = 1900m
        });
        Assert.Contains("accountId", wrong);

        await world.PostStatus(HttpStatusCode.NoContent, "lock", new
        {
            itemType = "Income",
            itemId = income,
            occurrenceDate = Ymd(payday),
            accountId = world.CheckingId,
            amount = 1900m
        });
        var row = Assert.Single(await world.Rows(), r => r.Description == "Paycheck");
        Assert.Equal(1900m, row.Amount);
        Assert.True(row.IsLocked);

        await world.PostStatus(HttpStatusCode.NoContent, "unlock", new
        {
            itemType = "Income",
            itemId = income,
            occurrenceDate = Ymd(payday),
            accountId = world.CheckingId
        });
        Assert.Equal(2000m, Assert.Single(await world.Rows(), r => r.Description == "Paycheck").Amount);
    }

    [Fact]
    public async Task LockValidation_IsProblemDetails()
    {
        await using var world = await LockWorld.CreateAsync("lock-validate");
        var day = Today.AddDays(5);
        var bill = await world.Expense("Water", 50m, day);
        var savings = await ApiTestUsers.PostAsync<AccountResponse>(world.Client, "/api/v1/accounts", new { type = "Savings", name = "Savings", balance = 0 });
        var transfer = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers", new
        {
            name = "Sweep",
            amount = 25,
            startDate = Ymd(day),
            frequency = "",
            categoryId = world.CategoryId,
            fromAccountId = world.CheckingId,
            toAccountId = savings.Id
        });

        Assert.Contains("dateOverride", await world.PostStatus(HttpStatusCode.BadRequest, "lock",
            new { itemType = "Expense", itemId = bill, occurrenceDate = Ymd(day) }));
        Assert.Contains("greater than 0", await world.PostStatus(HttpStatusCode.BadRequest, "lock",
            new { itemType = "Expense", itemId = bill, occurrenceDate = Ymd(day), amount = 0 }));
        Assert.Contains("dateOverride", await world.PostStatus(HttpStatusCode.BadRequest, "lock",
            new { itemType = "Expense", itemId = bill, occurrenceDate = Ymd(day), dateOverride = "soon" }));
        Assert.Contains("Expense and Income", await world.PostStatus(HttpStatusCode.BadRequest, "lock",
            new { itemType = "Transfer", itemId = transfer.Id, occurrenceDate = Ymd(day), accountId = world.CheckingId, amount = 20, dateOverride = Ymd(day.AddDays(1)) }));
        Assert.Contains("accountId", await world.PostStatus(HttpStatusCode.BadRequest, "lock",
            new { itemType = "Transfer", itemId = transfer.Id, occurrenceDate = Ymd(day), amount = 20 }));
        Assert.Contains("accountId", await world.PostStatus(HttpStatusCode.BadRequest, "unlock",
            new { itemType = "Transfer", itemId = transfer.Id, occurrenceDate = Ymd(day) }));
        await world.PostStatus(HttpStatusCode.NotFound, "lock",
            new { itemType = "Expense", itemId = 99999, occurrenceDate = Ymd(day) });

        Assert.DoesNotContain(await world.Rows(), r => r.IsLocked);
    }

    [Fact]
    public async Task Docs_DescribeExpenseAndIncomeLocks()
    {
        await using var world = await LockWorld.CreateAsync("lock-docs");
        var docs = await world.Client.GetStringAsync("/api/v1/docs?format=markdown");

        Assert.Contains(ApiVersionInfo.Changelog, entry => entry.Version == "2026-12-21.8");
        Assert.Contains("dateOverride", docs);
        Assert.Contains("originalDate", docs);
        Assert.Contains("occurrenceDate", docs);
    }

    private static string Ymd(DateTime value) => value.ToString("yyyy-MM-dd");

    private sealed class LockWorld : IAsyncDisposable
    {
        private LockWorld(BudgetApiFactory factory, HttpClient client, ApiUser user, int checkingId, int categoryId)
        {
            Factory = factory;
            Client = client;
            User = user;
            CheckingId = checkingId;
            CategoryId = categoryId;
        }

        public BudgetApiFactory Factory { get; }
        public HttpClient Client { get; }
        public ApiUser User { get; }
        public int CheckingId { get; }
        public int CategoryId { get; }

        public static async Task<LockWorld> CreateAsync(string name)
        {
            var factory = new BudgetApiFactory();
            var user = await ApiTestUsers.SeedAsync(factory, name);
            var client = ApiTestUsers.Client(factory, user.ApiKey);
            var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Checking",
                name = "Bills",
                balance = 1000
            });
            var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
            {
                name = "Utilities",
                type = "Fixed"
            });
            return new LockWorld(factory, client, user, checking.Id, category.Id);
        }

        public async Task<int> Expense(string name, decimal amount, DateTime start) =>
            (await ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/expenses", new
            {
                name,
                amount,
                startDate = Ymd(start),
                frequency = "",
                categoryId = CategoryId,
                paymentAccountId = CheckingId
            })).Id;

        public async Task<int> Income(string name, decimal amount, DateTime start) =>
            (await ApiTestUsers.PostAsync<RecurringItemResponse>(Client, "/api/v1/incomes", new
            {
                name,
                amount,
                startDate = Ymd(start),
                frequency = "",
                categoryId = CategoryId,
                depositAccountId = CheckingId
            })).Id;

        public async Task<string> PostStatus(HttpStatusCode expected, string action, object body)
        {
            var response = await Client.PostAsJsonAsync("/api/v1/projections/" + action, body, ApiTestUsers.Json);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == expected, $"{action} {(int)response.StatusCode} {text}");
            return text;
        }

        public async Task<List<Row>> Rows() =>
            await Client.GetFromJsonAsync<List<Row>>(
                $"/api/v1/projections/accounts/{CheckingId}?daysAhead=30", ApiTestUsers.Json) ?? [];

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private sealed class Row
    {
        public DateTime Date { get; set; }
        public DateTime? OriginalDate { get; set; }
        public DateTime OccurrenceDate { get; set; }
        public DateTime EffectiveDate { get; set; }
        public bool IsPastDue { get; set; }
        public string Description { get; set; } = "";
        public decimal Amount { get; set; }
        public decimal RunningBalance { get; set; }
        public bool IsLocked { get; set; }
        public decimal? LockedAmount { get; set; }
    }
}
