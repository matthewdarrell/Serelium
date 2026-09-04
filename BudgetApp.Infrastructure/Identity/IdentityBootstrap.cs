using BudgetApp.Core.Entities;
using BudgetApp.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Infrastructure.Identity;

public static class IdentityBootstrap
{
    public const string AdminUserName = "TheMallard";

    public static async Task EnsureAdminAsync(IServiceProvider services, IConfiguration config)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();

        if (await users.Users.AnyAsync())
            return;

        var password = config["ADMIN_BOOTSTRAP_PASSWORD"];
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException(
                "ADMIN_BOOTSTRAP_PASSWORD is not set. Add it to .env.prod / .env.staging so TheMallard can be created.");
        }

        var workspace = await db.Workspaces.OrderBy(w => w.Id).FirstOrDefaultAsync();
        if (workspace == null)
        {
            workspace = new Workspace { Name = "Personal", CreatedDate = DateTime.UtcNow };
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();
        }

        var admin = new ApplicationUser
        {
            UserName = AdminUserName,
            WorkspaceId = workspace.Id,
            IsSystemAdmin = true
        };
        var result = await users.CreateAsync(admin, password);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(e => e.Description));
            throw new InvalidOperationException($"Failed to create {AdminUserName}: {message}");
        }

        workspace.OwnerUserId = admin.Id;
        if (string.IsNullOrWhiteSpace(workspace.Name))
            workspace.Name = "Personal";
        await db.SaveChangesAsync();
    }
}
