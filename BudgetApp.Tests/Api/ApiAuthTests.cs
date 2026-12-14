using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Web.Api.V1;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BudgetApp.Tests.Api;

public class ApiAuthTests
{
    [Fact]
    public async Task MissingKey_IsRejected()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var response = await client.GetAsync("/api/v1/expenses");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task InvalidKey_IsRejected()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, "bgt_not-a-real-key");

        var response = await client.GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("invalid or revoked", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RevokedKey_IsRejected()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "revokee");

        CreatedApiKeyDto spare;
        using (var scope = factory.Services.CreateScope())
        {
            spare = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .CreateAsync(user.UserId, user.WorkspaceId, "spare");
        }
        Assert.StartsWith("bgt_", spare.PlaintextKey);

        using (var scope = factory.Services.CreateScope())
        {
            var revoked = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
                .RevokeAsync(spare.Id, user.UserId);
            Assert.True(revoked);
        }

        using var revokedClient = ApiTestUsers.Client(factory, spare.PlaintextKey);
        var me = await revokedClient.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task BearerHeader_ActsAsTheKeyUser()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "bearer");
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.ApiKey);

        var me = await client.GetFromJsonAsync<MeResponse>("/api/v1/me", ApiTestUsers.Json);

        Assert.NotNull(me);
        Assert.Equal(user.UserId, me!.UserId);
        Assert.Equal(user.WorkspaceId, me.WorkspaceId);
        Assert.True(me.IsWorkspaceOwner);
        Assert.Null(me.ActivePlanId);
    }

    [Fact]
    public async Task PlaintextKey_IsHashedAtRest()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "hasher");

        using var scope = factory.Services.CreateScope();
        var contextFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BudgetDbContext>>();
        using var db = await contextFactory.CreateDbContextAsync();
        var row = await db.ApiKeys.SingleAsync();

        Assert.Equal(ApiKeySecrets.Hash(user.ApiKey), row.KeyHash);
        Assert.NotEqual(user.ApiKey, row.KeyHash);
        Assert.NotEqual(user.ApiKey, row.KeyPrefix);
        Assert.StartsWith(row.KeyPrefix, user.ApiKey);
        Assert.True(row.KeyPrefix.Length < user.ApiKey.Length);
    }

    [Fact]
    public async Task OpenApiDocument_IsServedWithoutAKey()
    {
        using var factory = new BudgetApiFactory();
        using var client = ApiTestUsers.Client(factory, null);

        var response = await client.GetAsync("/api/v1/openapi.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/v1/expenses", json);
        Assert.Contains("X-Api-Key", json);
    }

    [Fact]
    public void CookieAuth_RemainsTheDefaultScheme()
    {
        using var factory = new BudgetApiFactory();
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;

        Assert.Equal(IdentityConstants.ApplicationScheme, options.DefaultAuthenticateScheme);
        Assert.Equal(IdentityConstants.ApplicationScheme, options.DefaultChallengeScheme);
        Assert.Contains(options.Schemes, scheme => scheme.Name == "ApiKey");
    }
}
