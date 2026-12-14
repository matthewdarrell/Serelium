using System.Net;
using System.Net.Http.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api.V1;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiKeyManagementTests
{
    [Fact]
    public async Task ApiKey_CannotCreateOrRevokeKeys()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "key-owner");
        using var client = ApiTestUsers.Client(factory, owner.ApiKey);

        var create = await client.PostAsJsonAsync("/api/v1/api-keys", new { name = "another" });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Contains("cannot create", await create.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var revoke = await client.DeleteAsync("/api/v1/api-keys/1");
        Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
        Assert.Contains("cannot revoke", await revoke.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var me = await client.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task OwnerCreatesForOwnWorkspace_AndCannotCreateForAnother()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "ws-owner");
        var other = await ApiTestUsers.SeedAsync(factory, "ws-other");

        using var scope = factory.Services.CreateScope();
        var keys = scope.ServiceProvider.GetRequiredService<IApiKeyService>();

        var created = await keys.CreateAsync(owner.UserId, owner.WorkspaceId, "owner-agent");
        Assert.StartsWith("bgt_", created.PlaintextKey);

        var denied = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            keys.CreateAsync(owner.UserId, other.WorkspaceId, "nope"));
        Assert.Contains("owner of this workspace", denied.Message);

        using var client = ApiTestUsers.Client(factory, created.PlaintextKey);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestUsers.Json);
        Assert.Equal(owner.WorkspaceId, me!.WorkspaceId);
        Assert.False(me.IsSystemAdmin);
        Assert.True(me.IsWorkspaceOwner);
    }

    [Fact]
    public async Task Member_CannotCreateOrRevoke()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "ws-with-member");

        string memberId;
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var member = new ApplicationUser
            {
                UserName = "plain-member",
                WorkspaceId = owner.WorkspaceId
            };
            var result = await users.CreateAsync(member, "Test-pass-1");
            Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
            memberId = member.Id;
        }

        using var scope2 = factory.Services.CreateScope();
        var keys = scope2.ServiceProvider.GetRequiredService<IApiKeyService>();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            keys.CreateAsync(memberId, owner.WorkspaceId, "member-key"));

        int keyId;
        using (var scope = factory.Services.CreateScope())
        {
            var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(owner.UserId, owner.WorkspaceId, "owner-key");
            keyId = created.Id;
        }

        using var scope3 = factory.Services.CreateScope();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            scope3.ServiceProvider.GetRequiredService<IApiKeyService>().RevokeAsync(keyId, memberId));
    }

    [Fact]
    public async Task AdminCreatesAKeyForAnotherWorkspace_AndThatKeyStaysThere()
    {
        using var factory = new BudgetApiFactory();
        var admin = await ApiTestUsers.SeedAsync(factory, "sys-admin", admin: true);
        var target = await ApiTestUsers.SeedAsync(factory, "target-owner");

        using var adminClient = ApiTestUsers.Client(factory, admin.ApiKey);
        var adminCategory = await ApiTestUsers.PostAsync<CategoryResponse>(adminClient, "/api/v1/categories", new { name = "AdminOnly", type = "Fixed" });
        var adminExpense = await ApiTestUsers.PostAsync<RecurringItemResponse>(adminClient, "/api/v1/expenses", new
        {
            name = "Admin rent",
            amount = 10,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = adminCategory.Id
        });

        using var targetClient = ApiTestUsers.Client(factory, target.ApiKey);
        var targetCategory = await ApiTestUsers.PostAsync<CategoryResponse>(targetClient, "/api/v1/categories", new { name = "Target", type = "Fixed" });
        var targetExpense = await ApiTestUsers.PostAsync<RecurringItemResponse>(targetClient, "/api/v1/expenses", new
        {
            name = "Target rent",
            amount = 20,
            startDate = "2026-01-01",
            frequency = "Monthly",
            categoryId = targetCategory.Id
        });

        CreatedApiKeyDto issued;
        using (var scope = factory.Services.CreateScope())
        {
            issued = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(admin.UserId, target.WorkspaceId, "agent-for-target");
        }

        using var agent = ApiTestUsers.Client(factory, issued.PlaintextKey);
        var me = await agent.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestUsers.Json);
        Assert.Equal(target.WorkspaceId, me!.WorkspaceId);
        Assert.Equal(target.UserId, me.UserId);
        Assert.False(me.IsSystemAdmin);

        var expenses = await agent.GetFromJsonAsync<List<RecurringItemResponse>>("/api/v1/expenses", ApiTestUsers.Json);
        Assert.Contains(expenses!, item => item.Id == targetExpense.Id);
        Assert.DoesNotContain(expenses!, item => item.Name == "Admin rent");

        var cross = await agent.GetAsync($"/api/v1/expenses/{adminExpense.Id}");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);

        var listed = await agent.GetFromJsonAsync<List<ApiKeySummaryDto>>("/api/v1/api-keys", ApiTestUsers.Json);
        Assert.All(listed!, key => Assert.Equal(target.WorkspaceId, key.WorkspaceId));
        Assert.Contains(listed!, key => key.Name == "agent-for-target" && key.CreatedByUserId == admin.UserId);
        Assert.DoesNotContain(listed!, key => key.WorkspaceId == admin.WorkspaceId);
    }

    [Fact]
    public async Task KeyStopsWorkingWhenTheWorkspaceLosesItsOwner()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "departing-owner");
        using var client = ApiTestUsers.Client(factory, owner.ApiKey);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var workspace = await db.Workspaces.SingleAsync(w => w.Id == owner.WorkspaceId);
            workspace.OwnerUserId = null;
            await db.SaveChangesAsync();
        }

        var after = await client.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task LastUsedAt_IsWrittenAtMostOnceAMinute()
    {
        using var factory = new BudgetApiFactory();
        var owner = await ApiTestUsers.SeedAsync(factory, "last-used");
        using var client = ApiTestUsers.Client(factory, owner.ApiKey);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        var first = await ReadLastUsedAsync(factory);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        var second = await ReadLastUsedAsync(factory);
        Assert.Equal(first, second);

        using (var scope = factory.Services.CreateScope())
        {
            var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
            using var db = await contextFactory.CreateDbContextAsync();
            var row = await db.ApiKeys.SingleAsync(k => k.Name == "test");
            row.LastUsedAt = DateTime.UtcNow - ApiKeyService.LastUsedWriteInterval - TimeSpan.FromSeconds(5);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        var third = await ReadLastUsedAsync(factory);
        Assert.NotNull(third);
        Assert.True(third > first);
    }

    private static async Task<DateTime?> ReadLastUsedAsync(BudgetApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
        using var db = await contextFactory.CreateDbContextAsync();
        var row = await db.ApiKeys.SingleAsync(k => k.Name == "test");
        return row.LastUsedAt;
    }
}
