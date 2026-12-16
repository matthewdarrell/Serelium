using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Core.Common;
using BudgetApp.Application.Interfaces;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api.V1;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class SaasTenantIsolationTests
{
    [Fact]
    public async Task SignedUpWorkspaces_CannotReadOrWriteEachOther()
    {
        using var factory = new SaasAppFactory();
        var alice = await SignUpAsync(factory, "alice@example.com");
        var bob = await SignUpAsync(factory, "bob@example.com");

        using var aliceApi = factory.CreateApi(alice.ApiKey);
        using var bobApi = factory.CreateApi(bob.ApiKey);

        var aliceCategory = await ApiTestUsers.PostAsync<CategoryResponse>(aliceApi, "/api/v1/categories", new { name = "AliceCategoryUnique", type = "Fixed" });
        var bobCategory = await ApiTestUsers.PostAsync<CategoryResponse>(bobApi, "/api/v1/categories", new { name = "BobCategoryUnique", type = "Fixed" });
        var aliceExpense = await ApiTestUsers.PostAsync<RecurringItemResponse>(aliceApi, "/api/v1/expenses", new
        {
            name = "AliceRentUnique",
            amount = 1500,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceCategory.Id
        });
        var bobExpense = await ApiTestUsers.PostAsync<RecurringItemResponse>(bobApi, "/api/v1/expenses", new
        {
            name = "BobRentUnique",
            amount = 900,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = bobCategory.Id
        });
        var aliceAccount = await ApiTestUsers.PostAsync<AccountResponse>(aliceApi, "/api/v1/accounts", new { type = "Checking", name = "AliceCashUnique", balance = 500 });
        var bobAccount = await ApiTestUsers.PostAsync<AccountResponse>(bobApi, "/api/v1/accounts", new { type = "Checking", name = "BobCashUnique", balance = 80 });
        var aliceIncome = await ApiTestUsers.PostAsync<RecurringItemResponse>(aliceApi, "/api/v1/incomes", new
        {
            name = "AlicePayUnique",
            amount = 2000,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceCategory.Id
        });
        var bobIncome = await ApiTestUsers.PostAsync<RecurringItemResponse>(bobApi, "/api/v1/incomes", new
        {
            name = "BobPayUnique",
            amount = 1000,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = bobCategory.Id
        });
        var aliceFeedback = await PostFeedbackAsync(aliceApi, "AliceFeedbackUnique");
        var bobFeedback = await PostFeedbackAsync(bobApi, "BobFeedbackUnique");

        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/expenses/{bobExpense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.PutAsJsonAsync($"/api/v1/expenses/{bobExpense.Id}", new
        {
            name = "StolenRent",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceCategory.Id
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.DeleteAsync($"/api/v1/expenses/{bobExpense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/accounts/{bobAccount.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.PutAsJsonAsync($"/api/v1/accounts/{bobAccount.Id}/balance", new { balance = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/incomes/{bobIncome.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.PutAsJsonAsync($"/api/v1/incomes/{bobIncome.Id}", new
        {
            name = "StolenPay",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceCategory.Id
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync($"/api/v1/feedback/{bobFeedback}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync("/api/v1/audit-events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await aliceApi.GetAsync("/api/v1/audit")).StatusCode);

        await AssertListHidesAsync(aliceApi, "/api/v1/expenses", "AliceRentUnique", "BobRentUnique");
        await AssertListHidesAsync(aliceApi, "/api/v1/accounts", "AliceCashUnique", "BobCashUnique");
        await AssertListHidesAsync(aliceApi, "/api/v1/incomes", "AlicePayUnique", "BobPayUnique");
        await AssertListHidesAsync(aliceApi, "/api/v1/categories", "AliceCategoryUnique", "BobCategoryUnique");
        await AssertListHidesAsync(aliceApi, "/api/v1/feedback", "AliceFeedbackUnique", "BobFeedbackUnique");

        var keys = await aliceApi.GetFromJsonAsync<List<ApiKeySummaryDto>>("/api/v1/api-keys", ApiTestUsers.Json);
        Assert.Contains(keys!, key => key.Name == "alice-agent" && key.WorkspaceId == alice.WorkspaceId);
        Assert.DoesNotContain(keys!, key => key.Name == "bob-agent" || key.WorkspaceId == bob.WorkspaceId);
        Assert.Equal(HttpStatusCode.Forbidden, (await aliceApi.PostAsJsonAsync("/api/v1/api-keys", new { name = "another" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await aliceApi.DeleteAsync($"/api/v1/api-keys/{bob.KeyId}")).StatusCode);

        var still = await bobApi.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{bobExpense.Id}", ApiTestUsers.Json);
        Assert.Equal("BobRentUnique", still!.Name);
        Assert.Equal(900, still.Amount);
        var cash = await bobApi.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{bobAccount.Id}", ApiTestUsers.Json);
        Assert.Equal(80, cash!.Balance);

        using var browser = factory.CreateBrowser();
        var signedIn = await SaasForms.LoginAsync(browser, "alice@example.com", SaasForms.Password);
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);

        var expenses = await SaasForms.ReadPageAsync(browser, "/expenses");
        var accounts = await SaasForms.ReadPageAsync(browser, "/accounts");
        var apiKeys = await SaasForms.ReadPageAsync(browser, "/api-keys");
        var people = await SaasForms.ReadPageAsync(browser, "/workspace-users");
        Assert.Contains("AliceRentUnique", expenses, StringComparison.Ordinal);
        Assert.DoesNotContain("BobRentUnique", expenses, StringComparison.Ordinal);
        Assert.Contains("AliceCashUnique", accounts, StringComparison.Ordinal);
        Assert.DoesNotContain("BobCashUnique", accounts, StringComparison.Ordinal);
        Assert.Contains("alice-agent", apiKeys, StringComparison.Ordinal);
        Assert.DoesNotContain("bob-agent", apiKeys, StringComparison.Ordinal);
        Assert.Contains("alice@example.com", people, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bob@example.com", people, StringComparison.OrdinalIgnoreCase);

        var cookieWrite = await browser.PutAsJsonAsync($"/api/v1/expenses/{bobExpense.Id}", new
        {
            name = "CookieSteal",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceCategory.Id
        });
        Assert.Equal(HttpStatusCode.Unauthorized, cookieWrite.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync($"/api/v1/expenses/{bobExpense.Id}")).StatusCode);
        still = await bobApi.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{bobExpense.Id}", ApiTestUsers.Json);
        Assert.Equal("BobRentUnique", still!.Name);

        var health = await browser.GetStringAsync("/healthz");
        Assert.DoesNotContain("AliceRentUnique", health, StringComparison.Ordinal);
        Assert.DoesNotContain("bob@example.com", health, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(alice.WorkspaceId, (await aliceApi.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestUsers.Json))!.WorkspaceId);
    }

    private static async Task<SignedUp> SignUpAsync(SaasAppFactory factory, string email)
    {
        using var client = factory.CreateBrowser();
        var signup = await SaasForms.SignupAsync(client, email);
        Assert.Equal(HttpStatusCode.OK, signup.StatusCode);
        var confirm = await client.GetAsync(SaasForms.LinkPath(factory.Email, email, "/verify-email"));
        Assert.Contains(SaasAccountCopy.EmailVerified, await confirm.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateAsync(user.Id, user.WorkspaceId, email.Split('@')[0] + "-agent");
        return new SignedUp(user.Id, user.WorkspaceId, created.PlaintextKey, created.Id);
    }

    private static async Task<int> PostFeedbackAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/api/v1/feedback", new
        {
            type = "FeatureRequest",
            source = "Agent",
            title,
            description = "Isolation check.",
            severity = "Low"
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("id").GetInt32();
    }

    private static async Task AssertListHidesAsync(HttpClient client, string url, string own, string other)
    {
        var text = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
        Assert.Contains(own, text, StringComparison.Ordinal);
        Assert.DoesNotContain(other, text, StringComparison.Ordinal);
    }

    private sealed record SignedUp(string UserId, int WorkspaceId, string ApiKey, int KeyId);
}
