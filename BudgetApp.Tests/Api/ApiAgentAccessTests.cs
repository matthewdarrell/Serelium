using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiAgentAccessTests
{
    [Fact]
    public async Task ExistingOwnerKey_StillListsKeysAndReadsMe()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "owner-scope");
        using var client = ApiTestUsers.Client(factory, owner.ApiKey);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me", ApiTestUsers.Json);
        Assert.Equal("Owner", me.GetProperty("keyScope").GetString());
        Assert.True(me.GetProperty("isWorkspaceOwner").GetBoolean());

        var keys = await client.GetAsync("/api/v1/api-keys");
        Assert.Equal(HttpStatusCode.OK, keys.StatusCode);
    }

    [Fact]
    public async Task AgentKey_CanReadBudget_AndIsRejectedOnAdminEndpoints()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "agent-scope");

        string agentKey;
        using (var scope = factory.Services.CreateScope())
        {
            var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(owner.UserId, owner.WorkspaceId, "assistant", ApiKeyScopes.Agent);
            agentKey = created.PlaintextKey;
            Assert.Equal(ApiKeyScopes.Agent, created.Scope);
        }

        using var client = ApiTestUsers.Client(factory, agentKey);
        var me = await client.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var meJson = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.Equal("Agent", meJson.RootElement.GetProperty("keyScope").GetString());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/expenses")).StatusCode);

        var listKeys = await client.GetAsync("/api/v1/api-keys");
        Assert.Equal(HttpStatusCode.Forbidden, listKeys.StatusCode);
        var billing = await client.GetAsync("/api/v1/billing");
        Assert.Equal(HttpStatusCode.Forbidden, billing.StatusCode);
    }

    [Fact]
    public async Task DeviceFlow_IssuesAgentKeyOnce_AfterOwnerApproves()
    {
        using var factory = new SaasAppFactory { SkipEmailVerification = true, BillingMode = "Free" };
        using var api = factory.CreateApi(null);
        const string email = "device.owner@example.com";

        using var browser = factory.CreateBrowser();
        var signup = await SaasForms.SignupAsync(browser, email);
        Assert.Equal(HttpStatusCode.OK, signup.StatusCode);
        var login = await SaasForms.LoginAsync(browser, email, SaasForms.Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var start = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email, agentName = "Test assistant" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using var started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var deviceCode = started.RootElement.GetProperty("device_code").GetString()!;
        var userCode = started.RootElement.GetProperty("user_code").GetString()!;
        Assert.Contains("/device", started.RootElement.GetProperty("verification_uri").GetString());

        var pending = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Equal(HttpStatusCode.BadRequest, pending.StatusCode);
        Assert.Contains("authorization_pending", await pending.Content.ReadAsStringAsync());

        var approve = await SaasForms.PostPageAsync(browser, "/device?user_code=" + Uri.EscapeDataString(userCode), new Dictionary<string, string>
        {
            ["UserCode"] = userCode
        });
        // Lookup posts back the page; approve needs the signed-in form.
        var page = await browser.GetAsync("/device?user_code=" + Uri.EscapeDataString(userCode));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Test assistant", html);
        Assert.Contains("cannot manage members", html);

        var approved = await browser.PostAsync("/device?handler=Approve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(html),
            ["UserCode"] = userCode
        }));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Contains("Approved", await approved.Content.ReadAsStringAsync());

        await Task.Delay(1100);
        var token = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        var tokenBody = await token.Content.ReadAsStringAsync();
        Assert.True(token.IsSuccessStatusCode, tokenBody);
        using var issued = JsonDocument.Parse(tokenBody);
        var access = issued.RootElement.GetProperty("access_token").GetString()!;
        Assert.StartsWith("bgt_", access);

        using var agent = factory.CreateApi(access);
        var me = await agent.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var meJson = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
        Assert.Equal("Agent", meJson.RootElement.GetProperty("keyScope").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/v1/api-keys")).StatusCode);

        var again = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.DoesNotContain(access, await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeviceFlow_PollFasterThanInterval_ReturnsSlowDown()
    {
        using var factory = new SaasAppFactory { SkipEmailVerification = true, BillingMode = "Free" };
        using var api = factory.CreateApi(null);
        var start = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email = "slow.owner@example.com", agentName = "Slow bot" });
        using var started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var deviceCode = started.RootElement.GetProperty("device_code").GetString()!;

        var first = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Contains("authorization_pending", await first.Content.ReadAsStringAsync());

        var second = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Contains("slow_down", await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeviceFlow_DenialExpiryAndReuse()
    {
        using var factory = new SaasAppFactory { SkipEmailVerification = true, BillingMode = "Free" };
        using var api = factory.CreateApi(null);
        const string email = "deny.owner@example.com";
        using var browser = factory.CreateBrowser();
        await SaasForms.SignupAsync(browser, email);
        await SaasForms.LoginAsync(browser, email, SaasForms.Password);

        var start = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email, agentName = "Deny bot" });
        using var started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var deviceCode = started.RootElement.GetProperty("device_code").GetString()!;
        var userCode = started.RootElement.GetProperty("user_code").GetString()!;

        var page = await browser.GetAsync("/device?user_code=" + Uri.EscapeDataString(userCode));
        var html = await page.Content.ReadAsStringAsync();
        var denied = await browser.PostAsync("/device?handler=Deny", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = SaasForms.Token(html),
            ["UserCode"] = userCode
        }));
        Assert.Contains("Denied", await denied.Content.ReadAsStringAsync());

        var poll = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode
        });
        Assert.Contains("access_denied", await poll.Content.ReadAsStringAsync());

        var expiredStart = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email, agentName = "Expire bot" });
        using var expiredJson = JsonDocument.Parse(await expiredStart.Content.ReadAsStringAsync());
        var expiredDevice = expiredJson.RootElement.GetProperty("device_code").GetString()!;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var row = await db.DeviceAuthorizations.OrderByDescending(item => item.Id).FirstAsync();
            row.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var expiredPoll = await api.PostAsJsonAsync("/api/v1/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = expiredDevice
        });
        Assert.Contains("expired_token", await expiredPoll.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DeviceFlow_RateLimitsStart_AndNothingIsCreatedBeforeApproval()
    {
        using var factory = new SaasAppFactory
        {
            SkipEmailVerification = true,
            BillingMode = "Free",
            DeviceStartPermitLimit = 2,
            DeviceEmailPermitLimit = 2
        };

        using var api = factory.CreateApi(null);
        const string email = "limit.owner@example.com";
        HttpResponseMessage? last = null;
        for (var i = 0; i < 3; i++)
            last = await api.PostAsJsonAsync("/api/v1/oauth/device", new { email, agentName = "Limit bot" });

        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);

        using var check = factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Equal(0, await db.Users.CountAsync(user => user.Email == email));
        Assert.True(await db.DeviceAuthorizations.AnyAsync());
        Assert.Equal(0, await db.ApiKeys.CountAsync());
    }

    [Fact]
    public async Task Mcp_RequiresKey_AndStaysInsideTheWorkspace()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "mcp-owner");
        var other = await ApiTestUsers.SeedAsync(factory, "mcp-other");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            db.Accounts.Add(new CheckingAccount
            {
                Name = "Owner checking",
                Balance = 42,
                WorkspaceId = owner.WorkspaceId,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            });
            db.Accounts.Add(new CheckingAccount
            {
                Name = "Other checking",
                Balance = 99,
                WorkspaceId = other.WorkspaceId,
                IsActive = true,
                CreatedDate = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        using var anonymous = ApiTestUsers.Client(factory, null);
        var unauth = await anonymous.PostAsync("/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            Encoding.UTF8,
            "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var client = ApiTestUsers.Client(factory, owner.ApiKey);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");

        var init = await client.PostAsync("/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            Encoding.UTF8,
            "application/json"));
        var initBody = await init.Content.ReadAsStringAsync();
        Assert.True(init.IsSuccessStatusCode, initBody);

        var list = await client.PostAsync("/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_accounts","arguments":{}}}""",
            Encoding.UTF8,
            "application/json"));
        var listBody = await list.Content.ReadAsStringAsync();
        Assert.True(list.IsSuccessStatusCode, listBody);
        Assert.Contains("Owner checking", listBody);
        Assert.DoesNotContain("Other checking", listBody);
        Assert.DoesNotContain(other.ApiKey, listBody);
    }

    [Fact]
    public async Task Mcp_Write_IsRefusedWhenBillingBlocksWrites()
    {
        using var factory = new SaasAppFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "mcp-gated");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(item => item.Id == user.WorkspaceId);
            workspace.SubscriptionStatus = BudgetApp.Core.Common.SubscriptionStatuses.Unpaid;
            workspace.GraceUntil = null;
            workspace.CurrentPeriodEnd = null;
            await db.SaveChangesAsync();
        }

        using var client = McpClient(factory, user.ApiKey);
        var body = await CallToolAsync(client, "create_category", new { name = "Nope", type = "Flexible" });
        Assert.Contains("Payment required", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("read-only", body, StringComparison.OrdinalIgnoreCase);

        var read = await CallToolAsync(client, "list_accounts", new { });
        Assert.DoesNotContain("Payment required", read, StringComparison.OrdinalIgnoreCase);

        var feedback = await CallToolAsync(client, "submit_feedback", new
        {
            type = "Bug",
            source = "Agent",
            title = "Billing gate",
            description = "Writes are blocked."
        });
        Assert.DoesNotContain("Payment required", feedback, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mcp_IsRateLimited_TheSameWayAsTheApi()
    {
        using var factory = new SaasAppFactory { ApiPermitLimit = 2 };
        var user = await ApiTestUsers.SeedAsync(factory, "mcp-rate");
        using var client = McpClient(factory, user.ApiKey);

        Assert.True((await InitializeAsync(client)).IsSuccessStatusCode);
        Assert.True((await client.PostAsync("/mcp", ToolCall("list_accounts", new { }))).IsSuccessStatusCode);
        var blocked = await client.PostAsync("/mcp", ToolCall("list_accounts", new { }));
        var text = await blocked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("Rate limit exceeded", text, StringComparison.Ordinal);
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Mcp_InvalidInput_IsRejectedLikeRest()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "mcp-validate");
        using var rest = ApiTestUsers.Client(factory, user.ApiKey);
        var restResponse = await rest.PostAsJsonAsync("/api/v1/expenses", new { name = "", amount = 10, startDate = "2026-01-01", categoryId = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, restResponse.StatusCode);
        var restBody = await restResponse.Content.ReadAsStringAsync();
        Assert.Contains("Name", restBody, StringComparison.OrdinalIgnoreCase);

        using var mcp = McpClient(factory, user.ApiKey);
        var mcpBody = await CallToolAsync(mcp, "create_expense", new
        {
            name = "",
            amount = 10,
            startDate = "2026-01-01",
            categoryId = 1
        });
        Assert.Contains("Name", mcpBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("at BudgetApp", mcpBody, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", mcpBody, StringComparison.OrdinalIgnoreCase);

        var badDays = await CallToolAsync(mcp, "get_projection_summaries", new { daysAhead = 0 });
        Assert.Contains("daysAhead must be between 1 and 3650", badDays, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_AgentKey_CannotReachApiKeysOrBilling()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "mcp-agent-scope");
        string agentKey;
        using (var scope = factory.Services.CreateScope())
        {
            var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(owner.UserId, owner.WorkspaceId, "assistant", ApiKeyScopes.Agent);
            agentKey = created.PlaintextKey;
        }

        using var client = McpClient(factory, agentKey);
        var keys = await CallToolAsync(client, "list_api_keys", new { });
        Assert.Contains("cannot manage API keys", keys, StringComparison.OrdinalIgnoreCase);
        var billing = await CallToolAsync(client, "get_billing", new { });
        Assert.Contains("billing", billing, StringComparison.OrdinalIgnoreCase);

        using var rest = ApiTestUsers.Client(factory, agentKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await rest.GetAsync("/api/v1/api-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rest.GetAsync("/api/v1/billing")).StatusCode);
    }

    private static HttpClient McpClient(WebApplicationFactory<Program> factory, string apiKey)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        return client;
    }

    private static HttpClient McpClient(SaasAppFactory factory, string apiKey)
    {
        var client = factory.CreateApi(apiKey);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        return client;
    }

    private static async Task<HttpResponseMessage> InitializeAsync(HttpClient client) =>
        await client.PostAsync("/mcp", new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
            Encoding.UTF8,
            "application/json"));

    private static StringContent ToolCall(string name, object arguments) =>
        new(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new { name, arguments }
        }), Encoding.UTF8, "application/json");

    private static async Task<string> CallToolAsync(HttpClient client, string name, object arguments)
    {
        var init = await InitializeAsync(client);
        Assert.True(init.IsSuccessStatusCode, await init.Content.ReadAsStringAsync());
        var response = await client.PostAsync("/mcp", ToolCall(name, arguments));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return body;
    }

    private static async Task<string> CallRawAsync(HttpClient client, string json)
    {
        var init = await InitializeAsync(client);
        Assert.True(init.IsSuccessStatusCode, await init.Content.ReadAsStringAsync());
        var response = await client.PostAsync("/mcp", new StringContent(json, Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return body;
    }
}
