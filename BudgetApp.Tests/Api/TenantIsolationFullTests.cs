using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using BudgetApp.Web.Api.V1;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

/// <summary>
/// Two workspaces. Workspace A tries to read or change workspace B's rows through
/// every id-bearing API route and through the matching application services.
/// A leak fails the build.
/// </summary>
public class TenantIsolationFullTests
{
    [Fact]
    public async Task WorkspaceA_CannotReadOrWriteWorkspaceB_ThroughApiOrServices()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "iso-alice");
        var bob = await ApiTestUsers.SeedAsync(factory, "iso-bob");
        using var aliceApi = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobApi = ApiTestUsers.Client(factory, bob.ApiKey);

        var bobWorld = await SeedWorldAsync(bobApi, "Bob");
        var aliceWorld = await SeedWorldAsync(aliceApi, "Alice");

        await AssertForeignReadsAreHidden(aliceApi, bobWorld);
        await AssertForeignWritesAreHidden(aliceApi, bobWorld, aliceWorld);
        await AssertListsDoNotLeak(aliceApi, bobWorld);
        await AssertServicesHideForeignIds(factory, alice, bobWorld);

        // Bob's data is unchanged after Alice's attempts.
        var bobExpense = await bobApi.GetFromJsonAsync<RecurringItemResponse>($"/api/v1/expenses/{bobWorld.ExpenseId}", ApiTestUsers.Json);
        Assert.Equal("Bob Rent", bobExpense!.Name);
        var bobAccount = await bobApi.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{bobWorld.CheckingId}", ApiTestUsers.Json);
        Assert.Equal(800, bobAccount!.Balance);
    }

    [Fact]
    public async Task WorkspaceA_CannotReachWorkspaceB_ThroughMcpDeviceFlowOrAuditLog()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "iso-mcp-alice");
        var bob = await ApiTestUsers.SeedAsync(factory, "iso-mcp-bob");
        using var aliceApi = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobApi = ApiTestUsers.Client(factory, bob.ApiKey);

        var bobWorld = await SeedWorldAsync(bobApi, "Bob");
        await SeedWorldAsync(aliceApi, "Alice");

        using (var scope = factory.Services.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<BudgetApp.Core.Interfaces.IAuditLog>();
            await audit.WriteAlwaysAsync(new BudgetApp.Core.Interfaces.AuditEntry
            {
                EventType = "AgentAction",
                WorkspaceId = bob.WorkspaceId,
                Summary = "Bob secret audit row",
                ActorUserId = bob.UserId
            });
            await audit.WriteAlwaysAsync(new BudgetApp.Core.Interfaces.AuditEntry
            {
                EventType = "AgentAction",
                WorkspaceId = alice.WorkspaceId,
                Summary = "Alice own audit row",
                ActorUserId = alice.UserId
            });

            var aliceRows = await audit.ListForWorkspaceAsync(alice.WorkspaceId);
            Assert.Contains(aliceRows, row => row.Summary == "Alice own audit row");
            Assert.DoesNotContain(aliceRows, row => row.Summary.Contains("Bob", StringComparison.Ordinal));
        }

        using var mcp = ApiTestUsers.Client(factory, alice.ApiKey);
        mcp.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        mcp.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        var init = await mcp.PostAsync("/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"iso","version":"1"}}}""",
            Encoding.UTF8, "application/json"));
        Assert.True(init.IsSuccessStatusCode, await init.Content.ReadAsStringAsync());

        var getAccount = await mcp.PostAsync("/mcp", ToolCall("get_account", new { accountId = bobWorld.CheckingId }));
        var getBody = await getAccount.Content.ReadAsStringAsync();
        Assert.True(getAccount.IsSuccessStatusCode, getBody);
        Assert.Contains("not found", getBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob Checking", getBody, StringComparison.Ordinal);

        var skip = await mcp.PostAsync("/mcp", ToolCall("skip_occurrence", new
        {
            itemType = "Expense",
            itemId = bobWorld.ExpenseId,
            occurrenceDate = bobWorld.ExpenseDate
        }));
        var skipBody = await skip.Content.ReadAsStringAsync();
        Assert.Contains("not found", skipBody, StringComparison.OrdinalIgnoreCase);

        var list = await mcp.PostAsync("/mcp", ToolCall("list_accounts", new { }));
        var listBody = await list.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Bob ", listBody, StringComparison.Ordinal);

        using var agent = await CreateAgentClient(factory, alice);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/v1/api-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync($"/api/v1/accounts/{bobWorld.CheckingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/v1/accounts")).StatusCode);

        using var anon = ApiTestUsers.Client(factory, null);
        var start = await anon.PostAsJsonAsync("/api/v1/oauth/device", new { email = "iso-mcp-bob@example.com", agentName = "Probe" });
        // Personal-mode seed users have no email, so the device start may 400. Either way it must not return Bob's budget.
        var startBody = await start.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Bob Checking", startBody, StringComparison.Ordinal);
        Assert.DoesNotContain(bob.ApiKey, startBody, StringComparison.Ordinal);

        var bobAccount = await bobApi.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{bobWorld.CheckingId}", ApiTestUsers.Json);
        Assert.Equal(800, bobAccount!.Balance);
    }

    [Fact]
    public async Task DeviceApprove_RejectsADifferentOwner()
    {
        using var factory = new SaasAppFactory { SkipEmailVerification = true, BillingMode = "Free" };
        using var api = factory.CreateApi(null);
        using var aliceBrowser = factory.CreateBrowser();
        using var bobBrowser = factory.CreateBrowser();

        await SaasForms.SignupAsync(aliceBrowser, "alice-device@example.com");
        await SaasForms.LoginAsync(aliceBrowser, "alice-device@example.com", SaasForms.Password);
        await SaasForms.SignupAsync(bobBrowser, "bob-device@example.com");
        await SaasForms.LoginAsync(bobBrowser, "bob-device@example.com", SaasForms.Password);

        var start = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email = "bob-device@example.com", agentName = "Bob assistant" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using var started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var userCode = started.RootElement.GetProperty("user_code").GetString()!;
        var deviceCode = started.RootElement.GetProperty("device_code").GetString()!;

        var page = await aliceBrowser.GetAsync("/device?user_code=" + Uri.EscapeDataString(userCode));
        var html = await page.Content.ReadAsStringAsync();
        var stolen = await aliceBrowser.PostAsync("/device?handler=Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(html),
            ["UserCode"] = userCode
        }));
        var stolenBody = await stolen.Content.ReadAsStringAsync();
        Assert.Contains("Sign in with the email this assistant used.", stolenBody, StringComparison.Ordinal);

        var poll = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Contains("authorization_pending", await poll.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Import_CannotPlantRowsInAnotherWorkspace()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        int workspaceA;
        int workspaceB;
        using (var setup = new BudgetDbContext(options))
        {
            var a = new Workspace { Name = "A", CreatedDate = DateTime.UtcNow };
            var b = new Workspace { Name = "B", CreatedDate = DateTime.UtcNow };
            setup.Workspaces.AddRange(a, b);
            await setup.SaveChangesAsync();
            workspaceA = a.Id;
            workspaceB = b.Id;
        }

        using (var ctxB = new BudgetDbContext(options))
        {
            ctxB.SetWorkspaceContext(workspaceB);
            var uow = new UnitOfWork(ctxB, workspaceB);
            await new CategoryService(uow, new PlanContextService()).CreateCategoryAsync(new Category
            {
                Name = "Bob secret",
                Type = BudgetApp.Core.Enums.CategoryType.Fixed,
                Color = "#112233"
            });
        }

        using (var ctxA = new BudgetDbContext(options))
        {
            ctxA.SetWorkspaceContext(workspaceA);
            var uow = new UnitOfWork(ctxA, workspaceA);
            var importer = new ImportExportService(uow);
            var json = $$"""
                {
                  "categories": [
                    { "id": 1, "workspaceId": {{workspaceB}}, "name": "Planted", "type": 0, "color": "#000000", "isActive": true }
                  ],
                  "accounts": [],
                  "expenses": [],
                  "incomes": [],
                  "transfers": []
                }
                """;
            await importer.ImportAllDataAsync(json);
        }

        using (var ctxB = new BudgetDbContext(options))
        {
            ctxB.SetWorkspaceContext(workspaceB);
            var names = await ctxB.Categories.Select(c => c.Name).ToListAsync();
            Assert.Contains("Bob secret", names);
            Assert.DoesNotContain("Planted", names);
        }

        using (var ctxA = new BudgetDbContext(options))
        {
            ctxA.SetWorkspaceContext(workspaceA);
            var planted = await ctxA.Categories.SingleAsync();
            Assert.Equal("Planted", planted.Name);
            Assert.Equal(workspaceA, planted.WorkspaceId);
        }
    }

    private static async Task AssertForeignReadsAreHidden(HttpClient alice, World bob)
    {
        string[] reads =
        [
            $"/api/v1/accounts/{bob.CheckingId}",
            $"/api/v1/accounts/{bob.CardId}",
            $"/api/v1/accounts/{bob.LoanId}",
            $"/api/v1/accounts/{bob.LoanId}/amortization",
            $"/api/v1/loans/{bob.LoanId}/summary",
            $"/api/v1/loans/{bob.LoanId}/schedule",
            $"/api/v1/loans/{bob.LoanId}/what-if",
            $"/api/v1/categories/{bob.CategoryId}",
            $"/api/v1/expenses/{bob.ExpenseId}",
            $"/api/v1/expenses/{bob.ExpenseId}/amount-history",
            $"/api/v1/incomes/{bob.IncomeId}",
            $"/api/v1/transfers/{bob.TransferId}",
            $"/api/v1/plans/{bob.PlanId}",
            $"/api/v1/projections/accounts/{bob.CheckingId}",
            $"/api/v1/projections/accounts/{bob.CheckingId}/balance?date={DateTime.UtcNow:yyyy-MM-dd}",
            $"/api/v1/projections/accounts/{bob.CheckingId}/overdraft",
            $"/api/v1/matches/{bob.MatchId}",
            $"/api/v1/feedback/{bob.FeedbackId}",
            $"/api/v1/bank-transactions/categories?accountId={bob.CheckingId}"
        ];

        foreach (var path in reads)
        {
            var response = await alice.GetAsync(path);
            Assert.True(
                response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest,
                $"GET {path} returned {(int)response.StatusCode}");
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Bob ", body, StringComparison.Ordinal);
        }

        var foreignList = await alice.GetAsync($"/api/v1/bank-transactions?accountId={bob.CheckingId}");
        Assert.Equal(HttpStatusCode.NotFound, foreignList.StatusCode);
        Assert.DoesNotContain("Bob ", await foreignList.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static async Task AssertForeignWritesAreHidden(HttpClient alice, World bob, World aliceWorld)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/accounts/{bob.CheckingId}", new
        {
            type = "Checking",
            name = "Stolen",
            balance = 1
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PatchAsJsonAsync($"/api/v1/accounts/{bob.CheckingId}", new { name = "Stolen" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/accounts/{bob.CheckingId}/balance", new { balance = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/accounts/{bob.CheckingId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/categories/{bob.CategoryId}", new
        {
            name = "StolenCat",
            type = "Fixed"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/categories/{bob.CategoryId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/expenses/{bob.ExpenseId}", new
        {
            name = "StolenRent",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceWorld.CategoryId
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PatchAsJsonAsync($"/api/v1/expenses/{bob.ExpenseId}", new { amount = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/expenses/{bob.ExpenseId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/incomes/{bob.IncomeId}", new
        {
            name = "StolenPay",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceWorld.CategoryId
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/incomes/{bob.IncomeId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/transfers/{bob.TransferId}", new
        {
            name = "StolenXfer",
            amount = 1,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = aliceWorld.CategoryId,
            fromAccountId = aliceWorld.CheckingId,
            toAccountId = aliceWorld.SavingsId
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/transfers/{bob.TransferId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync($"/api/v1/plans/{bob.PlanId}", new { name = "StolenPlan" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync($"/api/v1/plans/{bob.PlanId}/clone", new { name = "Clone" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsync($"/api/v1/plans/{bob.PlanId}/apply", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/plans/{bob.PlanId}")).StatusCode);

        var skip = await alice.PostAsJsonAsync("/api/v1/projections/skip", new
        {
            itemType = "Expense",
            itemId = bob.ExpenseId,
            occurrenceDate = bob.ExpenseDate
        });
        Assert.Equal(HttpStatusCode.NotFound, skip.StatusCode);

        var lockResponse = await alice.PostAsJsonAsync("/api/v1/projections/lock", new
        {
            itemType = "Expense",
            itemId = bob.ExpenseId,
            occurrenceDate = bob.ExpenseDate,
            amount = 1
        });
        Assert.Equal(HttpStatusCode.NotFound, lockResponse.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync("/api/v1/projections/unskip", new
        {
            itemType = "Expense",
            itemId = bob.ExpenseId,
            occurrenceDate = bob.ExpenseDate
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync("/api/v1/projections/unlock", new
        {
            itemType = "Expense",
            itemId = bob.ExpenseId,
            occurrenceDate = bob.ExpenseDate
        })).StatusCode);

        var ingest = await alice.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new
        {
            transactions = new[]
            {
                new
                {
                    providerTxnId = "steal-1",
                    accountId = bob.CheckingId,
                    date = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                    amount = -10,
                    name = "Nope"
                }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, ingest.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync($"/api/v1/matches/{bob.MatchId}/confirm", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync($"/api/v1/matches/{bob.MatchId}/reject", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsJsonAsync($"/api/v1/matches/{bob.MatchId}/undo", new { })).StatusCode);
        var foreignLink = await alice.PostAsJsonAsync("/api/v1/matches", new
        {
            bankTransactionId = bob.BankTxnId,
            expenseId = bob.ExpenseId,
            occurrenceDate = bob.ExpenseDate
        });
        Assert.True(
            foreignLink.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest,
            $"POST /api/v1/matches returned {(int)foreignLink.StatusCode}");

        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/v1/spend-review/dismissals/{bob.DismissalId}")).StatusCode);

        alice.DefaultRequestHeaders.Remove("X-Budget-Plan");
        alice.DefaultRequestHeaders.Add("X-Budget-Plan", bob.PlanId.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.GetAsync("/api/v1/expenses")).StatusCode);
        alice.DefaultRequestHeaders.Remove("X-Budget-Plan");
    }

    private static async Task AssertListsDoNotLeak(HttpClient alice, World bob)
    {
        async Task AssertNoBob(string path)
        {
            var json = await alice.GetStringAsync(path);
            Assert.DoesNotContain("Bob ", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Bob", json, StringComparison.Ordinal);
        }

        await AssertNoBob("/api/v1/accounts");
        await AssertNoBob("/api/v1/loans");
        await AssertNoBob("/api/v1/categories");
        await AssertNoBob("/api/v1/expenses");
        await AssertNoBob("/api/v1/incomes");
        await AssertNoBob("/api/v1/transfers");
        await AssertNoBob("/api/v1/plans");
        await AssertNoBob("/api/v1/projections/summaries");
        await AssertNoBob("/api/v1/projections/accounts");
        await AssertNoBob("/api/v1/projections/cash-flow");
        await AssertNoBob("/api/v1/projections/upcoming-bills");
        await AssertNoBob("/api/v1/forecast/overdrafts");
        await AssertNoBob("/api/v1/analysis");
        await AssertNoBob("/api/v1/bank-transactions");
        await AssertNoBob("/api/v1/matches");
        await AssertNoBob("/api/v1/spend-review");
        await AssertNoBob("/api/v1/spend-review/dismissals");
        await AssertNoBob("/api/v1/feedback");
        await AssertNoBob("/api/v1/api-keys");
        await AssertNoBob("/api/v1/me");

        _ = bob;
    }

    private static async Task AssertServicesHideForeignIds(BudgetApiFactory factory, ApiUser alice, World bob)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        db.SetWorkspaceContext(alice.WorkspaceId);
        var uow = new UnitOfWork(db, alice.WorkspaceId);
        var accounts = new AccountService(uow, new PlanContextService(), new PlanOverlayService());
        var expenses = new ExpenseService(uow, new PlanContextService(), new PlanOverlayService());
        var incomes = new IncomeService(uow, new PlanContextService(), new PlanOverlayService());
        var transfers = new TransferService(uow, new PlanContextService(), new PlanOverlayService());
        var categories = new CategoryService(uow, new PlanContextService());
        var plans = new BudgetPlanService(uow);

        Assert.Null(await accounts.GetAccountByIdAsync(bob.CheckingId));
        Assert.Null(await expenses.GetExpenseByIdAsync(bob.ExpenseId));
        Assert.Null(await incomes.GetIncomeByIdAsync(bob.IncomeId));
        Assert.Null(await transfers.GetTransferByIdAsync(bob.TransferId));
        Assert.Null(await categories.GetCategoryByIdAsync(bob.CategoryId));
        Assert.Null(await plans.GetPlanAsync(bob.PlanId));
        Assert.DoesNotContain(await accounts.GetAllAccountsAsync(), a => a.Name.StartsWith("Bob ", StringComparison.Ordinal));
    }

    private static async Task<World> SeedWorldAsync(HttpClient client, string prefix)
    {
        var category = await ApiTestUsers.PostAsync<CategoryResponse>(client, "/api/v1/categories", new { name = prefix + " Housing", type = "Fixed", color = "#112233" });
        var checking = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "Checking", name = prefix + " Checking", balance = prefix == "Bob" ? 800 : 500 });
        var savings = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "Savings", name = prefix + " Savings", balance = 50 });
        var card = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new { type = "CreditCard", name = prefix + " Card", creditLimit = 2000, currentBalance = 100 });
        var loan = await ApiTestUsers.PostAsync<AccountResponse>(client, "/api/v1/accounts", new
        {
            type = "Loan",
            name = prefix + " Loan",
            loanBalance = 1000,
            monthlyPayment = 50,
            interestRate = 5,
            loanPaymentDay = 12,
            paymentAccountId = checking.Id
        });
        var expenseDate = DateTime.UtcNow.Date.AddDays(4).ToString("yyyy-MM-dd");
        var expense = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/expenses", new
        {
            name = prefix + " Rent",
            amount = 200,
            startDate = expenseDate,
            frequency = "Monthly",
            categoryId = category.Id,
            paymentAccountId = checking.Id,
            amountPolicy = "Fixed"
        });
        var income = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/incomes", new
        {
            name = prefix + " Pay",
            amount = 1000,
            startDate = expenseDate,
            frequency = "Monthly",
            categoryId = category.Id,
            depositAccountId = checking.Id
        });
        var transfer = await ApiTestUsers.PostAsync<RecurringItemResponse>(client, "/api/v1/transfers", new
        {
            name = prefix + " Sweep",
            amount = 25,
            startDate = expenseDate,
            frequency = "Monthly",
            categoryId = category.Id,
            fromAccountId = checking.Id,
            toAccountId = savings.Id
        });
        var plan = await ApiTestUsers.PostAsync<PlanResponse>(client, "/api/v1/plans", new { name = prefix + " Plan" });

        var ingest = await client.PostAsJsonAsync("/api/v1/bank-transactions/ingest", new
        {
            transactions = new[]
            {
                new
                {
                    providerTxnId = prefix + "-txn-1",
                    accountId = checking.Id,
                    date = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"),
                    amount = -200,
                    name = prefix + " RENT PAYMENT",
                    merchantName = prefix + " Landlord"
                }
            }
        });
        ingest.EnsureSuccessStatusCode();
        var txns = await client.GetFromJsonAsync<List<BankTxnRow>>("/api/v1/bank-transactions?limit=10", ApiTestUsers.Json);
        var bankTxnId = txns!.Single(t => t.Name.Contains(prefix, StringComparison.Ordinal)).Id;

        await client.PostAsync("/api/v1/bank-transactions/match?dryRun=false", null);
        var matches = await client.GetFromJsonAsync<List<MatchRow>>("/api/v1/matches", ApiTestUsers.Json);
        var matchId = matches?.FirstOrDefault()?.Id ?? 0;

        var dismissal = await client.PostAsJsonAsync("/api/v1/spend-review/dismissals", new
        {
            kind = "Merchant",
            targetKey = prefix.ToLowerInvariant() + "-merchant",
            reason = prefix + " hide"
        });
        dismissal.EnsureSuccessStatusCode();
        using var dismissalDoc = JsonDocument.Parse(await dismissal.Content.ReadAsStringAsync());
        var dismissalId = dismissalDoc.RootElement.GetProperty("id").GetInt32();

        var feedback = await ApiTestUsers.PostAsync<FeedbackResponse>(client, "/api/v1/feedback", new
        {
            type = "FeatureRequest",
            source = "User",
            title = prefix + " feedback title",
            description = prefix + " feedback body for isolation"
        });

        return new World(
            category.Id, checking.Id, savings.Id, card.Id, loan.Id,
            expense.Id, income.Id, transfer.Id, plan.Id,
            bankTxnId, matchId, dismissalId, feedback.Id, expenseDate);
    }

    private sealed record World(
        int CategoryId, int CheckingId, int SavingsId, int CardId, int LoanId,
        int ExpenseId, int IncomeId, int TransferId, int PlanId,
        int BankTxnId, int MatchId, int DismissalId, int FeedbackId, string ExpenseDate);

    private sealed class BankTxnRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class MatchRow
    {
        public int Id { get; set; }
    }

    private static StringContent ToolCall(string name, object arguments) =>
        new(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new { name, arguments }
        }), Encoding.UTF8, "application/json");

    private static async Task<HttpClient> CreateAgentClient(BudgetApiFactory factory, ApiUser owner)
    {
        using var scope = factory.Services.CreateScope();
        var created = await scope.ServiceProvider.GetRequiredService<BudgetApp.Application.Interfaces.IApiKeyService>()
            .CreateAsync(owner.UserId, owner.WorkspaceId, "iso-agent", BudgetApp.Core.Common.ApiKeyScopes.Agent);
        return ApiTestUsers.Client(factory, created.PlaintextKey);
    }
}
