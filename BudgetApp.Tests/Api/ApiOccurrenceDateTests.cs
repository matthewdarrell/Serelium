using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiOccurrenceDateTests
{
    [Fact]
    public async Task DateOnly_SkipUnskipLockUnlock_UpdatesExpenseAndLoanProjections()
    {
        await using var world = await OccurrenceWorld.CreateAsync();

        var expenseBefore = world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay);
        Assert.Equal(-45m, expenseBefore.Amount);
        var loanBefore = world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay);
        var payingBefore = world.Require(await world.Rows(world.CheckingId), "Loan", world.LoanId, world.LoanDay);
        Assert.Equal(-loanBefore.Amount, payingBefore.Amount);
        var later = world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LaterLoanDay);

        await world.PostOk("skip", world.ExpenseBody(world.ExpenseDateOnly));
        await world.PostOk("skip", world.LoanBody(world.LoanDateOnly));
        world.RequireAbsent(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay);
        world.RequireAbsent(await world.Rows(world.CheckingId), "Loan", world.LoanId, world.LoanDay);
        world.RequireAbsent(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay);
        await world.AssertStoredDay("Expense", world.ExpenseId, world.ExpenseDay, amount: null);
        await world.AssertStoredDay("Loan", world.LoanId, world.LoanDay, amount: null);

        await world.PostOk("unskip", world.ExpenseBody(world.ExpenseDateOnly));
        await world.PostOk("unskip", world.LoanBody(world.LoanDateOnly));
        Assert.Equal(-45m, world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay).Amount);
        Assert.Equal(loanBefore.Amount, world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay).Amount);
        Assert.Equal(payingBefore.Amount, world.Require(await world.Rows(world.CheckingId), "Loan", world.LoanId, world.LoanDay).Amount);

        await world.PostOk("lock", world.ExpenseBody(world.ExpenseDateOnly, world.CheckingId, 12m));
        await world.PostOk("lock", world.LoanBody(world.LoanDateOnly, world.LoanId, 80m));
        var lockedExpense = world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay);
        Assert.Equal(-12m, lockedExpense.Amount);
        Assert.True(lockedExpense.IsLocked);
        Assert.Equal(12m, lockedExpense.LockedAmount);
        var lockedLoan = world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay);
        var lockedPaying = world.Require(await world.Rows(world.CheckingId), "Loan", world.LoanId, world.LoanDay);
        Assert.Equal(80m, lockedLoan.Amount);
        Assert.Equal(-80m, lockedPaying.Amount);
        Assert.True(lockedLoan.IsLocked);
        Assert.True(lockedPaying.IsLocked);
        Assert.Equal(later.Amount, world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LaterLoanDay).Amount);
        await world.AssertStoredDay("Expense", world.ExpenseId, world.ExpenseDay, amount: 12m);
        await world.AssertStoredDay("Loan", world.LoanId, world.LoanDay, amount: 80m);

        await world.PostOk("unlock", world.ExpenseBody(world.ExpenseDateOnly, world.CheckingId));
        await world.PostOk("unlock", world.LoanBody(world.LoanDateOnly, world.LoanId));
        var restoredExpense = world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay);
        Assert.Equal(-45m, restoredExpense.Amount);
        Assert.False(restoredExpense.IsLocked);
        var restoredLoan = world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay);
        Assert.Equal(loanBefore.Amount, restoredLoan.Amount);
        Assert.False(restoredLoan.IsLocked);
        Assert.Equal(payingBefore.Amount, world.Require(await world.Rows(world.CheckingId), "Loan", world.LoanId, world.LoanDay).Amount);
    }

    [Fact]
    public async Task UtcTimestampAndDateOnly_SkipAndUnskipEachOther()
    {
        await using var world = await OccurrenceWorld.CreateAsync();

        await world.PostOk("skip", world.ExpenseBody(world.ExpenseDateOnly));
        await world.AssertStoredDay("Expense", world.ExpenseId, world.ExpenseDay, amount: null);
        await world.PostOk("unskip", world.ExpenseBody(world.ExpenseDateOnly + "T00:00:00Z"));
        Assert.Equal(-45m, world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay).Amount);

        await world.PostOk("skip", world.LoanBody(world.LoanDateOnly + "T18:00:00Z"));
        await world.AssertStoredDay("Loan", world.LoanId, world.LoanDay, amount: null);
        world.RequireAbsent(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay);
        await world.PostOk("unskip", world.LoanBody(world.LoanDateOnly));
        Assert.NotNull(world.Find(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay));

        await world.PostOk("skip", world.ExpenseBody(world.ExpenseDateOnly + "T18:00:00Z"));
        await world.AssertStoredDay("Expense", world.ExpenseId, world.ExpenseDay, amount: null);
        await world.PostOk("unskip", world.ExpenseBody(world.ExpenseDateOnly));
        Assert.Equal(-45m, world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay).Amount);
    }

    [Fact]
    public async Task OffsetTimestamp_StoresTheUtcCalendarDay()
    {
        await using var world = await OccurrenceWorld.CreateAsync();

        await world.PostOk("skip", world.ExpenseBody(world.ExpenseDateOnly + "T12:00:00-05:00"));
        await world.AssertStoredDay("Expense", world.ExpenseId, world.ExpenseDay, amount: null);
        world.RequireAbsent(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay);
        await world.PostOk("unskip", world.ExpenseBody(world.ExpenseDateOnly));
        Assert.Equal(-45m, world.Require(await world.Rows(world.CheckingId), "Expense", world.ExpenseId, world.ExpenseDay).Amount);

        await world.PostOk("lock", world.LoanBody(world.LoanDateOnly + "T00:00:00+00:00", world.LoanId, 70m));
        await world.AssertStoredDay("Loan", world.LoanId, world.LoanDay, amount: 70m);
        Assert.Equal(70m, world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay).Amount);
        await world.PostOk("unlock", world.LoanBody(world.LoanDateOnly, world.LoanId));
        Assert.False(world.Require(await world.Rows(world.LoanId), "Loan", world.LoanId, world.LoanDay).IsLocked);
    }

    [Fact]
    public async Task InvalidOccurrenceDate_IsProblemDetails()
    {
        await using var world = await OccurrenceWorld.CreateAsync();
        var body = world.ExpenseBody("not-a-date");

        foreach (var action in new[] { "skip", "unskip", "lock", "unlock" })
        {
            var response = await world.Client.PostAsync(
                "/api/v1/projections/" + action,
                new StringContent(body, Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var json = JsonDocument.Parse(text);
            Assert.Equal(400, json.RootElement.GetProperty("status").GetInt32());
            Assert.Contains("occurrence", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class OccurrenceWorld : IAsyncDisposable
    {
        private OccurrenceWorld(
            BudgetApiFactory factory,
            HttpClient client,
            ApiUser user,
            int checkingId,
            int expenseId,
            int loanId,
            DateOnly expenseDay,
            DateOnly loanDay,
            DateOnly laterLoanDay)
        {
            Factory = factory;
            Client = client;
            User = user;
            CheckingId = checkingId;
            ExpenseId = expenseId;
            LoanId = loanId;
            ExpenseDay = expenseDay;
            LoanDay = loanDay;
            LaterLoanDay = laterLoanDay;
        }

        public BudgetApiFactory Factory { get; }
        public HttpClient Client { get; }
        public ApiUser User { get; }
        public int CheckingId { get; }
        public int ExpenseId { get; }
        public int LoanId { get; }
        public DateOnly ExpenseDay { get; }
        public DateOnly LoanDay { get; }
        public DateOnly LaterLoanDay { get; }
        public string ExpenseDateOnly => ExpenseDay.ToString("yyyy-MM-dd");
        public string LoanDateOnly => LoanDay.ToString("yyyy-MM-dd");

        public static async Task<OccurrenceWorld> CreateAsync()
        {
            var factory = new BudgetApiFactory();
            var user = await ApiTestUsers.SeedAsync(factory, "occ-dates");
            var client = ApiTestUsers.Client(factory, user.ApiKey);

            var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Checking",
                name = "Bills",
                balance = 5000
            });
            var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
            {
                name = "Housing",
                type = "Fixed"
            });
            var expenseDay = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(6));
            var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
            {
                name = "Power",
                amount = 45,
                startDate = expenseDay.ToString("yyyy-MM-dd"),
                frequency = "",
                categoryId = category.Id,
                paymentAccountId = checking.Id
            });

            var today = DateTime.UtcNow.Date;
            var paymentDay = today.Day < 28 ? today.Day + 1 : 1;
            var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
            {
                type = "Loan",
                name = "Auto",
                loanBalance = 1000,
                monthlyPayment = 100,
                interestRate = 0,
                loanPaymentDay = paymentDay,
                paymentAccountId = checking.Id
            });

            var world = new OccurrenceWorld(factory, client, user, checking.Id, expense.Id, loan.Id, expenseDay, default, default);
            var payments = (await world.Rows(loan.Id))
                .Where(row => row.Type == "Loan" && row.SourceItemId == loan.Id)
                .OrderBy(row => row.Date)
                .ToList();
            Assert.True(payments.Count >= 2, "expected two loan payments inside the projection window");
            return new OccurrenceWorld(
                factory,
                client,
                user,
                checking.Id,
                expense.Id,
                loan.Id,
                expenseDay,
                CalendarDay(payments[0].Date),
                CalendarDay(payments[1].Date));
        }

        public string ExpenseBody(string occurrenceDate, int? accountId = null, decimal? amount = null) =>
            Body("Expense", ExpenseId, occurrenceDate, accountId, amount);

        public string LoanBody(string occurrenceDate, int? accountId = null, decimal? amount = null) =>
            Body("Loan", LoanId, occurrenceDate, accountId, amount);

        public async Task PostOk(string action, string json)
        {
            var response = await Client.PostAsync(
                "/api/v1/projections/" + action,
                new StringContent(json, Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NoContent, action + " " + (int)response.StatusCode + " " + text);
        }

        public async Task<List<ProjectionRow>> Rows(int accountId)
        {
            var rows = await Client.GetFromJsonAsync<List<ProjectionRow>>(
                $"/api/v1/projections/accounts/{accountId}?daysAhead=120",
                ApiTestUsers.Json);
            return rows ?? [];
        }

        public ProjectionRow Require(IEnumerable<ProjectionRow> rows, string type, int sourceId, DateOnly day)
        {
            var match = Find(rows, type, sourceId, day);
            Assert.NotNull(match);
            return match!;
        }

        public void RequireAbsent(IEnumerable<ProjectionRow> rows, string type, int sourceId, DateOnly day) =>
            Assert.Null(Find(rows, type, sourceId, day));

        public ProjectionRow? Find(IEnumerable<ProjectionRow> rows, string type, int sourceId, DateOnly day) =>
            rows.SingleOrDefault(row => row.Type == type && row.SourceItemId == sourceId && CalendarDay(row.Date) == day);

        public async Task AssertStoredDay(string itemType, int itemId, DateOnly day, decimal? amount)
        {
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            db.SetWorkspaceContext(User.WorkspaceId);
            var row = await db.RecurringItemExceptions
                .SingleAsync(item => item.ItemType == itemType && item.ItemId == itemId && item.IsActive);
            Assert.Equal(DateTimeKind.Utc, row.SkipDate.Kind);
            Assert.Equal(0, row.SkipDate.TimeOfDay.Ticks);
            Assert.Equal(day, DateOnly.FromDateTime(row.SkipDate));
            Assert.Equal(amount, row.AmountOverride);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }

        private static string Body(string itemType, int itemId, string occurrenceDate, int? accountId, decimal? amount)
        {
            var account = accountId is int id ? ",\"accountId\":" + id.ToString() : "";
            var locked = amount is decimal value
                ? ",\"amount\":" + value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "";
            return "{\"itemType\":\"" + itemType + "\",\"itemId\":" + itemId
                + ",\"occurrenceDate\":\"" + occurrenceDate + "\"" + account + locked + "}";
        }
    }

    private static DateOnly CalendarDay(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        return DateOnly.FromDateTime(utc);
    }

    private sealed class ProjectionRow
    {
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }
        public string Type { get; set; } = "";
        public int? SourceItemId { get; set; }
        public bool IsLocked { get; set; }
        public decimal? LockedAmount { get; set; }
    }
}
