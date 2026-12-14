using BudgetApp.Application.DTOs;
using BudgetApp.Application.Services;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace BudgetApp.Tests.Services;

public class FeedbackServiceTests : IDisposable
{
    private readonly BudgetDbContext _context;

    public FeedbackServiceTests()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new BudgetDbContext(options);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task Submit_TrimsCanonicalizesAndStoresTheActingUser()
    {
        var workspace = await AddWorkspace("Household");
        var service = ServiceFor(workspace.Id, "owner-1", admin: false);

        var created = await service.SubmitAsync(new FeedbackDraft
        {
            Type = "bug",
            Source = "user",
            Title = "  Rent jumped  ",
            Description = "  The amount changed and I did not ask.  ",
            Severity = "high",
            Context = "  PATCH /expenses/4  ",
            AgentName = "  clerk  ",
            ApiKeyId = 9
        });

        Assert.Equal(FeedbackKinds.Bug, created.Type);
        Assert.Equal(FeedbackKinds.User, created.Source);
        Assert.Equal("Rent jumped", created.Title);
        Assert.Equal("The amount changed and I did not ask.", created.Description);
        Assert.Equal(FeedbackKinds.High, created.Severity);
        Assert.Equal("PATCH /expenses/4", created.Context);
        Assert.Equal("clerk", created.AgentName);
        Assert.Equal(FeedbackKinds.New, created.Status);
        Assert.Equal("owner-1", created.SubmittedByUserId);
        Assert.Equal(9, created.ApiKeyId);
        Assert.Null(created.AdminNote);
        Assert.Equal(workspace.Id, created.WorkspaceId);
    }

    [Fact]
    public async Task Submit_RejectsAnApiKeyAndDoesNotStoreIt()
    {
        var workspace = await AddWorkspace("Household");
        var service = ServiceFor(workspace.Id, "owner-1", admin: false);
        var secret = "bgt_" + new string('a', FeedbackGuard.MinimumSecretLength);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(Draft(title: "see " + secret)));

        Assert.Contains("API key", ex.Message);
        Assert.DoesNotContain(secret, ex.Message);
        Assert.Empty(await _context.FeedbackItems.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task Submit_AllowsADisplayPrefix()
    {
        var workspace = await AddWorkspace("Household");
        var service = ServiceFor(workspace.Id, "owner-1", admin: false);

        var created = await service.SubmitAsync(Draft(title: "prefix bgt_" + new string('a', 8)));

        Assert.Contains("bgt_", created.Title);
    }

    [Fact]
    public async Task DuplicateWithin24Hours_ThrowsAndKeepsTheOriginal()
    {
        var workspace = await AddWorkspace("Household");
        var service = ServiceFor(workspace.Id, "owner-1", admin: false);
        var first = await service.SubmitAsync(Draft());

        var ex = await Assert.ThrowsAsync<FeedbackDuplicateException>(() => service.SubmitAsync(Draft(title: "  Bill went up  ")));

        Assert.Equal(first.Id, ex.ExistingId);
        Assert.Equal(1, await _context.FeedbackItems.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task DuplicateOlderThan24Hours_IsAccepted()
    {
        var workspace = await AddWorkspace("Household");
        var old = new FeedbackItem
        {
            WorkspaceId = workspace.Id,
            Type = FeedbackKinds.Bug,
            Source = FeedbackKinds.Agent,
            Title = "Bill went up",
            Description = "The bill went up.",
            Status = FeedbackKinds.New,
            CreatedUtc = DateTime.UtcNow.AddHours(-25),
            UpdatedUtc = DateTime.UtcNow.AddHours(-25)
        };
        _context.FeedbackItems.Add(old);
        await _context.SaveChangesAsync();

        var created = await ServiceFor(workspace.Id, "owner-1", admin: false).SubmitAsync(Draft());

        Assert.NotEqual(old.Id, created.Id);
    }

    [Fact]
    public async Task SameTextInAnotherWorkspace_IsNotADuplicate()
    {
        var first = await AddWorkspace("Alpha");
        var second = await AddWorkspace("Beta");
        await ServiceFor(first.Id, "a", admin: false).SubmitAsync(Draft());
        var created = await ServiceFor(second.Id, "b", admin: false).SubmitAsync(Draft());

        Assert.Equal(second.Id, created.WorkspaceId);
        Assert.Equal(2, await _context.FeedbackItems.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task HourCap_ThrowsWhenTheWorkspaceAlreadyHas20()
    {
        var workspace = await AddWorkspace("Household");
        await Seed(workspace.Id, FeedbackService.MaxPerHour, DateTime.UtcNow.AddMinutes(-30));

        await Assert.ThrowsAsync<FeedbackRateLimitException>(() =>
            ServiceFor(workspace.Id, "owner-1", admin: false).SubmitAsync(Draft(title: "one more")));
    }

    [Fact]
    public async Task DayCap_ThrowsWhenTheWorkspaceAlreadyHas200OutsideTheHour()
    {
        var workspace = await AddWorkspace("Household");
        await Seed(workspace.Id, FeedbackService.MaxPerDay, DateTime.UtcNow.AddHours(-2));

        var ex = await Assert.ThrowsAsync<FeedbackRateLimitException>(() =>
            ServiceFor(workspace.Id, "owner-1", admin: false).SubmitAsync(Draft(title: "one more")));

        Assert.Contains(FeedbackService.MaxPerDay.ToString(), ex.Message);
        Assert.Contains("24", ex.Message);
    }

    [Fact]
    public async Task List_IsNewestFirstAndFiltersStatus_AndHidesOtherWorkspaces()
    {
        var alpha = await AddWorkspace("Alpha");
        var beta = await AddWorkspace("Beta");
        var older = await ServiceFor(alpha.Id, "a", admin: false).SubmitAsync(Draft(title: "Older"));
        var newer = await ServiceFor(alpha.Id, "a", admin: false).SubmitAsync(Draft(title: "Newer"));
        var betaItem = await ServiceFor(beta.Id, "b", admin: false).SubmitAsync(Draft(title: "Beta only"));

        var listed = await ServiceFor(alpha.Id, "a", admin: false).ListAsync(null, 200, 0);
        Assert.Equal(new[] { "Newer", "Older" }, listed.Select(item => item.Title).ToArray());

        var page = await ServiceFor(alpha.Id, "a", admin: false).ListAsync(FeedbackKinds.New, limit: 1, offset: 1);
        Assert.Equal(older.Id, Assert.Single(page).Id);

        await ServiceFor(alpha.Id, "admin", admin: true).UpdateForAdminAsync(newer.Id, "done", " shipped ");
        var done = await ServiceFor(alpha.Id, "a", admin: false).ListAsync("Done", 200, 0);
        Assert.Equal(newer.Id, Assert.Single(done).Id);
        Assert.Equal("shipped", (await ServiceFor(alpha.Id, "a", admin: false).GetAsync(newer.Id))!.AdminNote);
        Assert.Null(await ServiceFor(alpha.Id, "a", admin: false).GetAsync(betaItem.Id));
    }

    [Fact]
    public async Task Admin_ListsEveryWorkspace_AndUpdatesStatus_MemberCannot()
    {
        var alpha = await AddWorkspace("Alpha");
        var beta = await AddWorkspace("Beta");
        var alphaItem = await ServiceFor(alpha.Id, "a", admin: false).SubmitAsync(Draft(title: "Alpha bill"));
        var betaItem = await ServiceFor(beta.Id, "b", admin: false).SubmitAsync(Draft(title: "Beta bill"));

        var member = ServiceFor(alpha.Id, "a", admin: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => member.ListForAdminAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => member.UpdateForAdminAsync(betaItem.Id, FeedbackKinds.Done, "no"));

        var admin = ServiceFor(alpha.Id, "admin-user", admin: true);
        var all = await admin.ListForAdminAsync();
        Assert.Equal(new[] { "Beta bill", "Alpha bill" }, all.Select(item => item.Title).ToArray());
        Assert.Contains(all, item => item.Id == alphaItem.Id && item.WorkspaceName == "Alpha");
        Assert.Contains(all, item => item.Id == betaItem.Id && item.WorkspaceName == "Beta");

        await admin.UpdateForAdminAsync(betaItem.Id, "wontfix", "  not a budget bug  ");

        var updated = (await admin.ListForAdminAsync()).Single(item => item.Id == betaItem.Id);
        Assert.Equal(FeedbackKinds.WontFix, updated.Status);
        Assert.Equal("not a budget bug", updated.AdminNote);
        Assert.Equal(FeedbackKinds.New, (await admin.ListForAdminAsync()).Single(item => item.Id == alphaItem.Id).Status);
    }

    [Fact]
    public void CrossWorkspaceFeedbackQueries_AreOnlyTheAdminRepositoryMethods()
    {
        var root = RepoRoot();
        var production = ProductionFiles(root).ToList();

        var ignore = production
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("IgnoreQueryFilters", StringComparison.Ordinal)
                    && text.Contains("FeedbackItem", StringComparison.Ordinal);
            })
            .Select(Path.GetFileName)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(new[] { "FeedbackRepository.cs" }, ignore);

        var across = production
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("ListAcrossWorkspacesAsync(", StringComparison.Ordinal)
                    || text.Contains("FindAcrossWorkspacesAsync(", StringComparison.Ordinal);
            })
            .Select(Path.GetFileName)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(new[] { "FeedbackRepository.cs", "FeedbackService.cs", "IFeedbackRepository.cs" }, across);

        var api = Directory.GetFiles(Path.Combine(root, "BudgetApp.Web", "Api"), "*.cs", SearchOption.AllDirectories);
        Assert.DoesNotContain(api, path =>
        {
            var text = File.ReadAllText(path);
            return text.Contains("ListForAdminAsync", StringComparison.Ordinal)
                || text.Contains("UpdateForAdminAsync", StringComparison.Ordinal);
        });
    }

    private FeedbackService ServiceFor(int workspaceId, string userId, bool admin)
    {
        var workspace = new WorkspaceContext();
        workspace.Set(workspaceId, userId, admin, isWorkspaceOwner: true);
        return new FeedbackService(new UnitOfWork(_context, workspaceId), workspace);
    }

    private async Task<Workspace> AddWorkspace(string name)
    {
        var workspace = new Workspace { Name = name, CreatedDate = DateTime.UtcNow };
        _context.Workspaces.Add(workspace);
        await _context.SaveChangesAsync();
        return workspace;
    }

    private async Task Seed(int workspaceId, int count, DateTime createdUtc)
    {
        for (var i = 0; i < count; i++)
        {
            _context.FeedbackItems.Add(new FeedbackItem
            {
                WorkspaceId = workspaceId,
                Type = FeedbackKinds.Other,
                Source = FeedbackKinds.Agent,
                Title = "seed " + i,
                Description = "seeded",
                Status = FeedbackKinds.New,
                CreatedUtc = createdUtc,
                UpdatedUtc = createdUtc
            });
        }

        await _context.SaveChangesAsync();
    }

    private static FeedbackDraft Draft(string title = "Bill went up", string description = "The bill went up.") => new()
    {
        Type = FeedbackKinds.Bug,
        Source = FeedbackKinds.Agent,
        Title = title,
        Description = description
    };

    private static IEnumerable<string> ProductionFiles(string root)
    {
        foreach (var path in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path);
            if (relative.StartsWith("BudgetApp.Tests" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.Contains(Path.DirectorySeparatorChar + "Migrations" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            yield return path;
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BudgetApp.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find BudgetApp.sln from " + AppContext.BaseDirectory);
    }
}
