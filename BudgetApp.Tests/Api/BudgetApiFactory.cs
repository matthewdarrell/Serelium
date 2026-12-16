using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public sealed class BudgetApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = "BudgetApi_" + Guid.NewGuid().ToString("N");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Testing:UseInMemory", "true");
        builder.UseSetting("Testing:DatabaseName", _databaseName);
    }
}

public sealed record ApiUser(string UserId, int WorkspaceId, string ApiKey, string UserName);

public static class ApiTestUsers
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static HttpClient Client(BudgetApiFactory factory, string? apiKey)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        if (!string.IsNullOrEmpty(apiKey))
            client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        return client;
    }

    public static async Task<ApiUser> SeedAsync(WebApplicationFactory<Program> factory, string userName, bool admin = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var workspace = new Workspace
        {
            Name = userName + " budget",
            CreatedDate = DateTime.UtcNow
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var user = new ApplicationUser
        {
            UserName = userName,
            WorkspaceId = workspace.Id,
            IsSystemAdmin = admin
        };
        var result = await users.CreateAsync(user, "Test-pass-1");
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));

        workspace.OwnerUserId = user.Id;
        await db.SaveChangesAsync();

        var created = await scope.ServiceProvider.GetRequiredService<IApiKeyService>()
            .CreateAsync(user.Id, workspace.Id, "test");
        return new ApiUser(user.Id, workspace.Id, created.PlaintextKey, userName);
    }

    public static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} POST {url}: {text}");
        var value = JsonSerializer.Deserialize<T>(text, Json);
        Assert.NotNull(value);
        return value!;
    }
}
