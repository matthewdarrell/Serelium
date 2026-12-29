using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Web.Api.V1;

namespace BudgetApp.Tests.Api;

/// <summary>
/// Credit-card payment transfers over the agent API: <c>useDynamicAmount</c> must target a credit
/// card (400 otherwise), dynamic amounts floor at $0, and fixed paydowns stop at the card's debt.
/// </summary>
public class ApiCardPaymentTransferTests
{
    private static string Ymd(DateTime day) => day.ToString("yyyy-MM-dd");
    private static DateTime Today => DateTime.UtcNow.Date;

    private sealed class World : IAsyncDisposable
    {
        public required BudgetApiFactory Factory { get; init; }
        public required HttpClient Client { get; init; }
        public required int CategoryId { get; init; }
        public required int CheckingId { get; init; }
        public required int SavingsId { get; init; }

        public static async Task<World> CreateAsync(string name)
        {
            var factory = new BudgetApiFactory();
            var user = await ApiTestUsers.SeedAsync(factory, name);
            var client = ApiTestUsers.Client(factory, user.ApiKey);
            var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = "Cards", type = "Fixed" });
            var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "Checking", name = "Checking", balance = 5000 });
            var savings = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "Savings", name = "Savings", balance = 100 });
            return new World { Factory = factory, Client = client, CategoryId = category.Id, CheckingId = checking.Id, SavingsId = savings.Id };
        }

        public async Task<int> CardAsync(decimal debt, decimal limit = 5000m) =>
            (await ApiTestUsers.PostAsync<AccountResponse>(Client, "/api/v1/accounts", new
            {
                type = "CreditCard",
                name = "X1 Card",
                creditLimit = limit,
                currentBalance = debt,
                statementBalance = Math.Max(0m, debt),
                statementDay = Today.AddDays(20).Day
            })).Id;

        public object TransferBody(int? toAccountId, bool dynamic, decimal amount = 184m, string? dynamicType = "CurrentBalance") => new
        {
            name = "Card payment",
            amount,
            startDate = Ymd(Today.AddDays(1)),
            frequency = "Monthly",
            categoryId = CategoryId,
            fromAccountId = CheckingId,
            toAccountId,
            useDynamicAmount = dynamic,
            dynamicAmountType = dynamicType
        };

        public async Task<List<JsonElement>> RowsAsync(int accountId, int daysAhead) =>
            await Client.GetFromJsonAsync<List<JsonElement>>(
                $"/api/v1/projections/accounts/{accountId}?daysAhead={daysAhead}", ApiTestUsers.Json) ?? [];

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private static List<decimal> TransferAmounts(IEnumerable<JsonElement> rows) =>
        rows.Where(r => r.GetProperty("type").GetString() == "Transfer")
            .OrderBy(r => r.GetProperty("date").GetDateTime())
            .Select(r => r.GetProperty("amount").GetDecimal())
            .ToList();

    [Fact]
    public async Task AgentCreatesDynamicTransfer_ToCheckingOrSavings_Is400WithAToAccountIdError()
    {
        await using var world = await World.CreateAsync("dyn-reject");

        foreach (var target in new[] { world.SavingsId, world.CheckingId })
        {
            var response = await world.Client.PostAsJsonAsync("/api/v1/transfers", world.TransferBody(target, dynamic: true));
            var text = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var json = JsonDocument.Parse(text);
            var errors = json.RootElement.GetProperty("errors").EnumerateObject().Single();
            Assert.Equal("toaccountid", errors.Name.ToLowerInvariant());
            Assert.Contains("credit card", errors.Value[0].GetString());
        }

        var list = await world.Client.GetFromJsonAsync<List<RecurringItemResponse>>("/api/v1/transfers", ApiTestUsers.Json);
        Assert.Empty(list!);
    }

    [Fact]
    public async Task AgentCreatesDynamicTransfer_WithNoToAccountOrAnUnknownOne_Is400()
    {
        await using var world = await World.CreateAsync("dyn-missing");

        var none = await world.Client.PostAsJsonAsync("/api/v1/transfers", world.TransferBody(null, dynamic: true));
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("credit card", await none.Content.ReadAsStringAsync());

        var unknown = await world.Client.PostAsJsonAsync("/api/v1/transfers", world.TransferBody(99999, dynamic: true));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("not found", await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AgentCreatesDynamicTransfer_ToCreditCard_Succeeds_AndFixedTransfersToAnyAccountStillDo()
    {
        await using var world = await World.CreateAsync("dyn-ok");
        var card = await world.CardAsync(debt: 640m);

        var dynamic = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers", world.TransferBody(card, dynamic: true));
        var fixedToSavings = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers",
            world.TransferBody(world.SavingsId, dynamic: false, amount: 50m, dynamicType: null));

        Assert.True(dynamic.UseDynamicAmount);
        Assert.Equal(184m, dynamic.Amount);
        Assert.Equal(640m, dynamic.ResolvedNextAmount);
        Assert.NotNull(dynamic.ResolvedNextDate);
        Assert.False(fixedToSavings.UseDynamicAmount);
        Assert.Null(fixedToSavings.ResolvedNextAmount);
        Assert.Null(fixedToSavings.ResolvedNextDate);
    }

    [Fact]
    public async Task AgentPutsTransferToDynamic_Needs_ACreditCardTarget()
    {
        await using var world = await World.CreateAsync("dyn-put");
        var card = await world.CardAsync(debt: 640m);
        var transfer = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers",
            world.TransferBody(world.SavingsId, dynamic: false, amount: 50m, dynamicType: null));

        var bad = await world.Client.PutAsJsonAsync($"/api/v1/transfers/{transfer.Id}", world.TransferBody(world.SavingsId, dynamic: true));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("credit card", await bad.Content.ReadAsStringAsync());
        Assert.False((await world.Client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/transfers/{transfer.Id}", ApiTestUsers.Json))!.UseDynamicAmount);

        var good = await world.Client.PutAsJsonAsync($"/api/v1/transfers/{transfer.Id}", world.TransferBody(card, dynamic: true));
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.True((await world.Client.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/transfers/{transfer.Id}", ApiTestUsers.Json))!.UseDynamicAmount);
    }

    [Fact]
    public async Task AgentProjectsDynamicPayment_OnACardInCredit_AsZeroOnBothSides()
    {
        await using var world = await World.CreateAsync("dyn-floor");
        var card = await world.CardAsync(debt: -200m);
        await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers", world.TransferBody(card, dynamic: true));

        Assert.Equal([0m, 0m, 0m], TransferAmounts(await world.RowsAsync(card, 70)).Take(3));
        Assert.Equal([0m, 0m, 0m], TransferAmounts(await world.RowsAsync(world.CheckingId, 70)).Take(3));
        var summaries = await world.Client.GetFromJsonAsync<Dictionary<int, JsonElement>>(
            "/api/v1/projections/summaries?daysAhead=70", ApiTestUsers.Json);
        Assert.Equal(5000m, summaries![world.CheckingId].GetProperty("projectedBalance").GetDecimal());
    }

    [Fact]
    public async Task AgentProjectsFixedPaydown_ThatStopsAtPayoff_AndEveryEndpointAgrees()
    {
        await using var world = await World.CreateAsync("fixed-cap");
        var card = await world.CardAsync(debt: 500m);
        await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers",
            world.TransferBody(card, dynamic: false, dynamicType: null));

        Assert.Equal([-184m, -184m, -132m, 0m, 0m], TransferAmounts(await world.RowsAsync(world.CheckingId, 130)));
        Assert.Equal([184m, 184m, 132m, 0m, 0m], TransferAmounts(await world.RowsAsync(card, 130)));

        var summaries = await world.Client.GetFromJsonAsync<Dictionary<int, JsonElement>>(
            "/api/v1/projections/summaries?daysAhead=130", ApiTestUsers.Json);
        Assert.Equal(5000m, summaries![card].GetProperty("projectedBalance").GetDecimal());
        Assert.Equal(4500m, summaries[world.CheckingId].GetProperty("projectedBalance").GetDecimal());

        var forecast = await world.Client.GetFromJsonAsync<OverdraftForecastResponse>(
            "/api/v1/forecast/overdrafts?daysAhead=130", ApiTestUsers.Json);
        var cardRow = forecast!.Accounts.Single(a => a.AccountId == card);
        Assert.Equal(5000m, cardRow.AvailableCredit + cardRow.CurrentBalance);
        Assert.Equal(5000m, cardRow.ProjectedBalance);
    }

    [Fact]
    public async Task AgentLocksACardPaydownOccurrence_LockedAmountIsKept()
    {
        await using var world = await World.CreateAsync("fixed-lock");
        var card = await world.CardAsync(debt: 100m);
        var transfer = await ApiTestUsers.PostAsync<RecurringItemResponse>(world.Client, "/api/v1/transfers",
            world.TransferBody(card, dynamic: false, dynamicType: null));

        var lockResponse = await world.Client.PostAsJsonAsync("/api/v1/projections/lock", new
        {
            itemType = "Transfer",
            itemId = transfer.Id,
            occurrenceDate = Ymd(Today.AddDays(1)),
            accountId = world.CheckingId,
            amount = 184
        });
        Assert.Equal(HttpStatusCode.NoContent, lockResponse.StatusCode);

        Assert.Equal(-184m, TransferAmounts(await world.RowsAsync(world.CheckingId, 10)).First());
        Assert.Equal(100m, TransferAmounts(await world.RowsAsync(card, 10)).First());
    }

    [Fact]
    public async Task Docs_DescribeCardPaymentTransferRules()
    {
        await using var world = await World.CreateAsync("card-docs");

        var version = await world.Client.GetFromJsonAsync<JsonElement>("/api/v1/docs", ApiTestUsers.Json);
        Assert.Equal(ApiVersionInfo.DocsVersion, version.GetProperty("docsVersion").GetString());
        JsonElement? cardPayment = null;
        foreach (var entry in version.GetProperty("changelog").EnumerateArray())
        {
            if (entry.GetProperty("version").GetString() == "2026-12-26.2")
            {
                cardPayment = entry;
                break;
            }
        }
        Assert.True(cardPayment.HasValue, "changelog is missing 2026-12-26.2");
        Assert.Contains("useDynamicAmount", cardPayment.Value.GetRawText());

        var markdown = await world.Client.GetStringAsync("/api/v1/docs?format=markdown");
        Assert.Contains("requires toAccountId to be a credit card", markdown);
        Assert.Contains("remaining debt", markdown);
        Assert.Contains("never below $0", markdown);
        Assert.Contains("true requires toAccountId to be a credit card", markdown);
    }
}
