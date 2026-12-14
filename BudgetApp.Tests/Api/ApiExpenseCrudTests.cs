using System.Net;
using System.Net.Http.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiExpenseCrudTests
{
    [Fact]
    public async Task UserCreatesUpdatesAndDeletesAnExpense()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "spender");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new
        {
            name = "Housing",
            type = "Fixed"
        });

        var createdResponse = await client.PostAsJsonAsync("/api/v1/expenses", new
        {
            name = "Rent",
            description = "Apartment",
            amount = 1500,
            startDate = "2026-01-01",
            frequency = "Monthly",
            expenseType = "Fixed",
            categoryId = category.Id
        });
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await createdResponse.Content.ReadFromJsonAsync<RecurringItemResponse>(ApiTestUsers.Json);
        Assert.NotNull(created);
        Assert.Equal(1500, created!.Amount);
        Assert.Equal(category.Id, created.CategoryId);
        Assert.True(created.IsActive);

        var listed = await client.GetFromJsonAsync<List<RecurringItemResponse>>("/api/v1/expenses", ApiTestUsers.Json);
        Assert.Contains(listed!, item => item.Id == created.Id && item.Name == "Rent");

        var updatedResponse = await client.PutAsJsonAsync($"/api/v1/expenses/{created.Id}", new
        {
            name = "Rent",
            description = "Apartment",
            amount = 1600,
            startDate = "2026-01-01",
            frequency = "Monthly",
            frequencyInterval = 1,
            expenseType = "Fixed",
            categoryId = category.Id
        });
        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = await updatedResponse.Content.ReadFromJsonAsync<RecurringItemResponse>(ApiTestUsers.Json);
        Assert.Equal(1600, updated!.Amount);

        var fetched = await client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(1600, fetched!.Amount);

        var deleted = await client.DeleteAsync($"/api/v1/expenses/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/expenses/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task MissingName_IsRejected()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "invalid");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var response = await client.PostAsJsonAsync("/api/v1/expenses", new
        {
            amount = 10,
            startDate = "2026-01-01",
            categoryId = 1
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("name", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlanHeader_OverridesTheExpenseWithoutChangingTheRealBudget()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "planner");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Food", type = "Flexible" });
        var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name = "Groceries",
            amount = 400,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "Cut back" });

        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());

        var overridden = await planClient.PutAsJsonAsync($"/api/v1/expenses/{expense.Id}", new
        {
            name = "Groceries",
            amount = 250,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });
        Assert.Equal(HttpStatusCode.OK, overridden.StatusCode);

        var real = await client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{expense.Id}", ApiTestUsers.Json);
        var inPlan = await planClient.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{expense.Id}", ApiTestUsers.Json);
        var me = await planClient.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestUsers.Json);

        Assert.Equal(400, real!.Amount);
        Assert.Equal(250, inPlan!.Amount);
        Assert.Equal(plan.Id, me!.ActivePlanId);
    }
}
