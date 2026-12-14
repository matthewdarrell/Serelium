using System.Net;
using System.Net.Http.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiWorkspaceIsolationTests
{
    [Fact]
    public async Task KeyCannotReadOrModifyAnotherWorkspacesExpenses()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var category = await ApiTestUsers.PostAsync<CategoryResponse>(aliceClient, "/api/v1/categories", new { name = "Housing", type = "Fixed" });
        var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(aliceClient, "/api/v1/expenses", new
        {
            name = "Rent",
            amount = 1500,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });

        var bobList = await bobClient.GetFromJsonAsync<List<RecurringItemResponse>>("/api/v1/expenses", ApiTestUsers.Json);
        Assert.NotNull(bobList);
        Assert.DoesNotContain(bobList!, item => item.Id == expense.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await bobClient.GetAsync($"/api/v1/expenses/{expense.Id}")).StatusCode);

        var bobUpdate = await bobClient.PutAsJsonAsync($"/api/v1/expenses/{expense.Id}", new
        {
            name = "Stolen",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = category.Id
        });
        Assert.Equal(HttpStatusCode.NotFound, bobUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bobClient.DeleteAsync($"/api/v1/expenses/{expense.Id}")).StatusCode);

        var still = await aliceClient.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{expense.Id}", ApiTestUsers.Json);
        Assert.Equal("Rent", still!.Name);
        Assert.Equal(1500, still.Amount);
    }

    [Fact]
    public async Task KeyCannotUpdateAnotherWorkspacesAccountBalance()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice-cash");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob-cash");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var checking = await ApiTestUsers.PostAsync<AccountResponse>(aliceClient, "/api/v1/accounts", new
        {
            type = "Checking",
            name = "Main",
            balance = 500
        });
        var card = await ApiTestUsers.PostAsync<AccountResponse>(aliceClient, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 2000,
            currentBalance = 400
        });

        Assert.Equal(HttpStatusCode.NotFound, (await bobClient.GetAsync($"/api/v1/accounts/{checking.Id}")).StatusCode);

        var stealCash = await bobClient.PutAsJsonAsync($"/api/v1/accounts/{checking.Id}/balance", new { balance = 1 });
        var stealDebt = await bobClient.PutAsJsonAsync($"/api/v1/accounts/{card.Id}/balance", new { currentBalance = 1 });
        Assert.Equal(HttpStatusCode.NotFound, stealCash.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stealDebt.StatusCode);

        var cash = await aliceClient.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{checking.Id}", ApiTestUsers.Json);
        var debt = await aliceClient.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{card.Id}", ApiTestUsers.Json);
        Assert.Equal(500, cash!.Balance);
        Assert.Equal(400, debt!.CurrentBalance);
        Assert.Equal(1600, debt.Balance);
    }

    [Fact]
    public async Task OtherWorkspacesPlanHeader_IsRejected()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice-plan");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob-plan");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var plan = await ApiTestUsers.PostAsync<PlanResponse>(aliceClient, "/api/v1/plans", new { name = "Alice only" });
        bobClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());

        var response = await bobClient.GetAsync("/api/v1/expenses");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
