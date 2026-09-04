using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Services;

public class WorkspaceQueryFilterTests
{
    [Fact]
    public void EveryWorkspaceScopedEntity_HasAQueryFilter()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new BudgetDbContext(options);
        var model = context.Model;

        var missing = new List<string>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var clr = entityType.ClrType;
            if (!typeof(IWorkspaceScoped).IsAssignableFrom(clr))
                continue;
            if (entityType.BaseType != null && typeof(IWorkspaceScoped).IsAssignableFrom(entityType.BaseType.ClrType))
                continue;

            if (entityType.GetQueryFilter() == null)
                missing.Add(clr.Name);
        }

        Assert.True(missing.Count == 0, "Missing workspace query filter: " + string.Join(", ", missing));
    }
}
