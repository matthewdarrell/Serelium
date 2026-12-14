using System.Net;
using System.Net.Http.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiProjectionTests
{
    [Fact]
    public async Task MissingRecurringItem_IsNotFound_ForSkipUnskipLockAndUnlock()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "skipper");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var body = new
        {
            itemType = "Expense",
            itemId = 99999,
            occurrenceDate = "2026-02-01",
            accountId = 1,
            amount = 25
        };

        foreach (var path in new[] { "skip", "unskip", "lock", "unlock" })
        {
            var response = await client.PostAsJsonAsync($"/api/v1/projections/{path}", body);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Contains("not found", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Skip_ExistingExpense_Succeeds_AndAnotherWorkspaceIsNotFound()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "skip-owner");
        var other = await ApiTestUsers.SeedAsync(factory, "skip-other");
        using var client = ApiTestUsers.Client(factory, owner.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Bills", type = "Fixed" });
        var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name = "Power",
            amount = 80,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });

        var skip = await client.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Expense",
            itemId = expense.Id,
            occurrenceDate = "2026-02-01"
        });
        Assert.Equal(HttpStatusCode.NoContent, skip.StatusCode);

        using var intruder = ApiTestUsers.Client(factory, other.ApiKey);
        var hidden = await intruder.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Expense",
            itemId = expense.Id,
            occurrenceDate = "2026-03-01"
        });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task Skip_PlanOnlyExpense_IsNotFoundOnTheRealBudget()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "plan-skip");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Fun", type = "Flexible" });
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "Trip" });

        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());
        var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(planClient, "/api/v1/expenses", new
        {
            name = "Tickets",
            amount = 200,
            startDate = "2026-06-01",
            frequency = "Monthly",
            categoryId = category.Id
        });

        var real = await client.PostAsJsonAsync("/api/v1/projections/lock", new
        {
            itemType = "Expense",
            itemId = expense.Id,
            occurrenceDate = "2026-06-01",
            accountId = 1,
            amount = 200
        });
        Assert.Equal(HttpStatusCode.NotFound, real.StatusCode);

        var inPlan = await planClient.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Expense",
            itemId = expense.Id,
            occurrenceDate = "2026-06-01"
        });
        Assert.Equal(HttpStatusCode.NoContent, inPlan.StatusCode);
    }
}
