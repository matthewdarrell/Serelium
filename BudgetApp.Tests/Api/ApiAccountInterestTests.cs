using System.Net;
using System.Net.Http.Json;
using System.Text;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

public class ApiAccountInterestTests
{
    [Fact]
    public async Task AgentCreatesSavingsWithApy_ReadsItBackWithDefaultPostingDay()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "saver");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Savings",
            name = "HYSA",
            balance = 10_000,
            apy = 4.00
        });

        Assert.Equal(4.00m, created.Apy);
        Assert.Null(created.InterestPostingDay);
        Assert.Equal(31, created.EffectiveInterestPostingDay);
        Assert.Null(created.Apr);
        Assert.Null(created.AccruesInterest);

        var fetched = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{created.Id}", ApiTestUsers.Json);
        Assert.Equal(4.00m, fetched!.Apy);
    }

    [Fact]
    public async Task AgentCreatesCardWithApr_FieldsRoundTripAndProjectionChargesInterest()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "carder");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 10_000,
            currentBalance = 5_000,
            statementDay = 12,
            accruesInterest = true,
            apr = 24.99,
            promoAprEndDate = "2027-01-01"
        });

        Assert.True(created.AccruesInterest);
        Assert.Equal(24.99m, created.Apr);
        Assert.Null(created.InterestPostingDay);
        Assert.Equal(12, created.EffectiveInterestPostingDay);
        Assert.Equal(new DateTime(2027, 1, 1), created.PromoAprEndDate!.Value.Date);
        Assert.Null(created.Apy);

        var noPromo = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"promoAprEndDate\":null}"));
        Assert.Equal(HttpStatusCode.OK, noPromo.StatusCode);

        var rows = await client.GetFromJsonAsync<List<ProjectionItem>>(
            $"/api/v1/projections/accounts/{created.Id}?daysAhead=45", ApiTestUsers.Json);
        var charge = rows!.First(r => r.Type == "Interest");
        Assert.Equal("Interest charge", charge.Description);
        Assert.True(charge.Amount < 0);
        Assert.Equal(12, charge.Date.Day);
        Assert.False(charge.CanSkip);

        var summaries = await client.GetFromJsonAsync<Dictionary<int, AccountProjectionSummary>>(
            "/api/v1/projections/summaries?daysAhead=45", ApiTestUsers.Json);
        Assert.True(summaries![created.Id].ProjectedInterestCharged > 0);
    }

    [Fact]
    public async Task CardWithoutOptIn_DefaultsToNoInterest()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "transactor");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Amex",
            creditLimit = 10_000,
            currentBalance = 5_000,
            apr = 29.99
        });

        Assert.False(created.AccruesInterest);
        Assert.Null(created.EffectiveInterestPostingDay);

        var rows = await client.GetFromJsonAsync<List<ProjectionItem>>(
            $"/api/v1/projections/accounts/{created.Id}?daysAhead=120", ApiTestUsers.Json);
        Assert.DoesNotContain(rows!, r => r.Type == "Interest");
    }

    [Fact]
    public async Task PutWithoutInterestFields_KeepsThem_PatchNullClears()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "editor");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Savings",
            name = "HYSA",
            balance = 1_000,
            apy = 4.25,
            interestPostingDay = 15
        });

        var put = await client.PutAsJsonAsync($"/api/v1/accounts/{created.Id}", new { type = "Savings", name = "Renamed", balance = 1_000 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var afterPut = await put.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.Equal("Renamed", afterPut!.Name);
        Assert.Equal(4.25m, afterPut.Apy);
        Assert.Equal(15, afterPut.InterestPostingDay);

        var patchDay = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"interestPostingDay\":28}"));
        var afterDay = await patchDay.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.Equal(4.25m, afterDay!.Apy);
        Assert.Equal(28, afterDay.InterestPostingDay);

        var patchClear = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"apy\":null}"));
        Assert.Equal(HttpStatusCode.OK, patchClear.StatusCode);
        var cleared = await patchClear.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.Null(cleared!.Apy);
        Assert.Null(cleared.EffectiveInterestPostingDay);
        Assert.Equal(28, cleared.InterestPostingDay);
    }

    [Fact]
    public async Task CardPatch_TurnsAccrualOnAndOff()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "toggler");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var created = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "CreditCard",
            name = "Visa",
            creditLimit = 5_000,
            currentBalance = 1_000,
            apr = 19.99
        });

        var on = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"accruesInterest\":true,\"interestPostingDay\":31}"));
        var enabled = await on.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.True(enabled!.AccruesInterest);
        Assert.Equal(19.99m, enabled.Apr);
        Assert.Equal(31, enabled.EffectiveInterestPostingDay);

        var nullFlag = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"accruesInterest\":null}"));
        Assert.Equal(HttpStatusCode.BadRequest, nullFlag.StatusCode);

        var off = await client.PatchAsync($"/api/v1/accounts/{created.Id}", Json("{\"accruesInterest\":false}"));
        var disabled = await off.Content.ReadFromJsonAsync<AccountResponse>(ApiTestUsers.Json);
        Assert.False(disabled!.AccruesInterest);
        Assert.Equal(19.99m, disabled.Apr);
    }

    [Theory]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apy\":100.01}")]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apy\":-1}")]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apy\":4,\"interestPostingDay\":0}")]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apy\":4,\"interestPostingDay\":32}")]
    [InlineData("{\"type\":\"CreditCard\",\"name\":\"X\",\"accruesInterest\":true,\"apr\":101}")]
    [InlineData("{\"type\":\"CreditCard\",\"name\":\"X\",\"apy\":4}")]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apr\":20}")]
    [InlineData("{\"type\":\"Checking\",\"name\":\"X\",\"accruesInterest\":true}")]
    [InlineData("{\"type\":\"Checking\",\"name\":\"X\",\"promoAprEndDate\":\"2027-01-01\"}")]
    [InlineData("{\"type\":\"Loan\",\"name\":\"X\",\"interestPostingDay\":5}")]
    [InlineData("{\"type\":\"CreditCard\",\"name\":\"X\",\"promoAprEndDate\":\"1900-01-01\"}")]
    public async Task InvalidInterestInput_IsRejected(string body)
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "validator");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var response = await client.PostAsync("/api/v1/accounts", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("{\"type\":\"Savings\",\"name\":\"X\",\"apy\":0,\"interestPostingDay\":1}")]
    [InlineData("{\"type\":\"Checking\",\"name\":\"X\",\"apy\":100,\"interestPostingDay\":31}")]
    [InlineData("{\"type\":\"CreditCard\",\"name\":\"X\",\"accruesInterest\":true,\"apr\":0}")]
    public async Task BoundaryInterestInput_IsAccepted(string body)
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "boundary");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var response = await client.PostAsync("/api/v1/accounts", Json(body));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task PlanOverlayApy_AppearsOnlyInThePlanProjection()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "planner");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var savings = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Savings",
            name = "Savings",
            balance = 10_000
        });
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = "Move to HYSA" });
        using var planClient = ApiTestUsers.Client(factory, user.ApiKey);
        planClient.DefaultRequestHeaders.Add("X-Budget-Plan", plan.Id.ToString());

        var patched = await planClient.PatchAsync($"/api/v1/accounts/{savings.Id}", Json("{\"apy\":4.5}"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);

        var planRows = await planClient.GetFromJsonAsync<List<ProjectionItem>>(
            $"/api/v1/projections/accounts/{savings.Id}?daysAhead=120", ApiTestUsers.Json);
        var realRows = await client.GetFromJsonAsync<List<ProjectionItem>>(
            $"/api/v1/projections/accounts/{savings.Id}?daysAhead=120", ApiTestUsers.Json);
        var real = await client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{savings.Id}", ApiTestUsers.Json);
        var inPlan = await planClient.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{savings.Id}", ApiTestUsers.Json);

        Assert.Contains(planRows!, r => r.Type == "Interest" && r.Amount > 0);
        Assert.DoesNotContain(realRows!, r => r.Type == "Interest");
        Assert.Null(real!.Apy);
        Assert.Equal(4.5m, inPlan!.Apy);
    }

    [Fact]
    public async Task DocsVersion_IsBumpedForInterest()
    {
        using var factory = new BudgetApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/docs");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains(ApiVersionInfo.Changelog, entry => entry.Version == "2026-12-21.5");
        Assert.Equal(ApiVersionInfo.DocsVersion, response.Headers.GetValues("X-Serelium-Docs-Version").Single());
        Assert.Contains("interestPostingDay", body);
        Assert.Contains("accruesInterest", body);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}
