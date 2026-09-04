using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Services;

public class WorkspaceIsolationTests : IDisposable
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly DbContextOptions<BudgetDbContext> _options;

    public WorkspaceIsolationTests()
    {
        _options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(_dbName)
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
    }

    [Fact]
    public async Task UserInWorkspaceA_CannotSeeWorkspaceBAccounts()
    {
        int workspaceA;
        int workspaceB;
        using (var setup = new BudgetDbContext(_options))
        {
            var a = new Workspace { Name = "A", CreatedDate = DateTime.UtcNow };
            var b = new Workspace { Name = "B", CreatedDate = DateTime.UtcNow };
            setup.Workspaces.AddRange(a, b);
            await setup.SaveChangesAsync();
            workspaceA = a.Id;
            workspaceB = b.Id;
        }

        using (var ctxA = new BudgetDbContext(_options))
        {
            ctxA.SetWorkspaceContext(workspaceA);
            var uow = new UnitOfWork(ctxA, workspaceA);
            var accounts = new AccountService(uow, new PlanContextService(), new PlanOverlayService());
            await accounts.CreateAccountAsync(new CheckingAccount { Name = "A checking", Balance = 100m });
        }

        using (var ctxB = new BudgetDbContext(_options))
        {
            ctxB.SetWorkspaceContext(workspaceB);
            var uow = new UnitOfWork(ctxB, workspaceB);
            var accounts = new AccountService(uow, new PlanContextService(), new PlanOverlayService());
            await accounts.CreateAccountAsync(new CheckingAccount { Name = "B checking", Balance = 200m });

            var visible = (await accounts.GetActiveAccountsAsync()).ToList();
            Assert.Single(visible);
            Assert.Equal("B checking", visible[0].Name);
        }

        using (var ctxA = new BudgetDbContext(_options))
        {
            ctxA.SetWorkspaceContext(workspaceA);
            var uow = new UnitOfWork(ctxA, workspaceA);
            var accounts = new AccountService(uow, new PlanContextService(), new PlanOverlayService());
            var visible = (await accounts.GetActiveAccountsAsync()).ToList();
            Assert.Single(visible);
            Assert.Equal("A checking", visible[0].Name);
        }
    }

    [Fact]
    public async Task Import_DoesNotDeleteOtherWorkspace()
    {
        int workspaceA;
        int workspaceB;
        using (var setup = new BudgetDbContext(_options))
        {
            var a = new Workspace { Name = "A", CreatedDate = DateTime.UtcNow };
            var b = new Workspace { Name = "B", CreatedDate = DateTime.UtcNow };
            setup.Workspaces.AddRange(a, b);
            await setup.SaveChangesAsync();
            workspaceA = a.Id;
            workspaceB = b.Id;
        }

        using (var ctxB = new BudgetDbContext(_options))
        {
            ctxB.SetWorkspaceContext(workspaceB);
            var uow = new UnitOfWork(ctxB, workspaceB);
            var categories = new CategoryService(uow, new PlanContextService());
            await categories.CreateCategoryAsync(new Category
            {
                Name = "Keep me",
                Type = CategoryType.Flexible
            });
        }

        using (var ctxA = new BudgetDbContext(_options))
        {
            ctxA.SetWorkspaceContext(workspaceA);
            var uow = new UnitOfWork(ctxA, workspaceA);
            var importer = new ImportExportService(uow);
            var json = await importer.ExportAllDataAsync();
            await importer.ImportAllDataAsync(json);
        }

        using (var ctxB = new BudgetDbContext(_options))
        {
            ctxB.SetWorkspaceContext(workspaceB);
            var uow = new UnitOfWork(ctxB, workspaceB);
            var categories = new CategoryService(uow, new PlanContextService());
            var remaining = (await categories.GetAllCategoriesAsync()).ToList();
            Assert.Contains(remaining, c => c.Name == "Keep me");
        }
    }

    [Fact]
    public void AnonymousContext_SeesNoTenantRows()
    {
        using var ctx = new BudgetDbContext(_options);
        ctx.Workspaces.Add(new Workspace { Name = "A", CreatedDate = DateTime.UtcNow });
        ctx.SaveChanges();
        ctx.SetWorkspaceContext(ctx.Workspaces.Single().Id);
        ctx.Categories.Add(new Category { Name = "Hidden from anon", Type = CategoryType.Flexible });
        ctx.SaveChanges();

        using var anon = new BudgetDbContext(_options);
        Assert.Empty(anon.Categories.ToList());
        Assert.Empty(anon.Accounts.ToList());
        Assert.Empty(anon.BudgetPlans.ToList());
    }

    public void Dispose()
    {
    }
}
