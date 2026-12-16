using BudgetApp.Application.Services;
using BudgetApp.Core.Billing;
using BudgetApp.Core.Common;
using BudgetApp.Core.Configuration;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Enums;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Billing;
using BudgetApp.Infrastructure.Data;
using BudgetApp.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BudgetApp.Tests.Billing;

public class EntitlementRulesTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(SubscriptionStatuses.None, false)]
    [InlineData(SubscriptionStatuses.Unpaid, false)]
    [InlineData(SubscriptionStatuses.Active, true)]
    [InlineData("paused", false)]
    public void Status_AllowsOrBlocks_WithoutAWindow(string status, bool allowed)
    {
        Assert.Equal(allowed, EntitlementRules.WritesAllowed(status, Now.AddDays(1), Now.AddDays(1), Now.AddDays(1), Now));
    }

    [Fact]
    public void Trialing_StopsAtTheTrialEnd()
    {
        Assert.True(EntitlementRules.WritesAllowed(SubscriptionStatuses.Trialing, Now.AddMinutes(1), null, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Trialing, Now, null, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Trialing, Now.AddMinutes(-1), null, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Trialing, null, null, null, Now));
    }

    [Fact]
    public void PastDue_StopsWhenGraceIsMissingOrExpired()
    {
        Assert.True(EntitlementRules.WritesAllowed(SubscriptionStatuses.PastDue, null, Now.AddMinutes(1), null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.PastDue, null, Now, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.PastDue, null, Now.AddMinutes(-1), null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.PastDue, null, null, null, Now));
    }

    [Fact]
    public void Canceled_AllowsWritesOnlyInsideThePaidPeriod()
    {
        Assert.True(EntitlementRules.WritesAllowed(SubscriptionStatuses.Canceled, null, null, Now.AddMinutes(1), Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Canceled, null, null, Now, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Canceled, null, null, null, Now));
    }

    [Fact]
    public void Incomplete_FollowsTheLocalTrial()
    {
        Assert.True(EntitlementRules.WritesAllowed(SubscriptionStatuses.Incomplete, Now.AddDays(1), null, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Incomplete, Now.AddMinutes(-1), null, null, Now));
        Assert.False(EntitlementRules.WritesAllowed(SubscriptionStatuses.Incomplete, null, null, null, Now));
    }

    [Fact]
    public async Task Service_BypassesAdmin_AndDoesNotBlockAMissingWorkspace()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using (var db = new BudgetDbContext(options))
        {
            db.Workspaces.Add(new Workspace
            {
                Name = "Unpaid",
                SubscriptionStatus = SubscriptionStatuses.Unpaid,
                CreatedDate = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var factory = new SingleDbContextFactory(options);
        await using var lookup = factory.CreateDbContext();
        var id = lookup.Workspaces.Single().Id;
        var saas = Options.Create(new SaasOptions { Enabled = true, GraceDays = 7 });

        var nobody = new WorkspaceContext();
        var open = await new EntitlementService(saas, nobody, factory).CurrentAsync();
        Assert.True(open.WritesAllowed);
        Assert.True(open.SaasEnabled);

        var admin = new WorkspaceContext();
        admin.Set(id, "admin", isSystemAdmin: true, isWorkspaceOwner: false);
        var bypass = await new EntitlementService(saas, admin, factory).CurrentAsync();
        Assert.True(bypass.WritesAllowed);
        Assert.Equal(SubscriptionStatuses.Unpaid, bypass.Status);

        var member = new WorkspaceContext();
        member.Set(id, "member", isSystemAdmin: false, isWorkspaceOwner: true);
        var gated = await new EntitlementService(saas, member, factory).CurrentAsync();
        Assert.False(gated.WritesAllowed);

        var off = await new EntitlementService(Options.Create(new SaasOptions { Enabled = false }), member, factory).CurrentAsync();
        Assert.False(off.SaasEnabled);
        Assert.True(off.WritesAllowed);
    }

    [Fact]
    public async Task UnitOfWork_BlocksTenantWrites_AndStillAllowsExportFeedbackAndKeyUpdates()
    {
        var options = new DbContextOptionsBuilder<BudgetDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new BudgetDbContext(options);
        var workspace = new Workspace
        {
            Name = "Gated",
            SubscriptionStatus = SubscriptionStatuses.Unpaid,
            CreatedDate = DateTime.UtcNow
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        db.SetWorkspaceContext(workspace.Id);
        db.Categories.Add(new Category { Name = "Food", Type = CategoryType.Flexible, WorkspaceId = workspace.Id });
        var key = new ApiKey
        {
            UserId = "user",
            CreatedByUserId = "user",
            WorkspaceId = workspace.Id,
            Name = "agent",
            KeyPrefix = "bgt_test",
            KeyHash = "abc"
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync();

        var context = new WorkspaceContext();
        context.Set(workspace.Id, "user", isSystemAdmin: false, isWorkspaceOwner: true);
        var saas = Options.Create(new SaasOptions { Enabled = true });
        var entitlements = new EntitlementService(saas, context, new SingleDbContextFactory(options));
        var gated = new UnitOfWork(db, workspace.Id, saas, entitlements);

        var exported = await new BudgetApp.Application.Services.ImportExportService(gated).ExportAllDataAsync();
        Assert.Contains("Food", exported, StringComparison.Ordinal);

        key.LastUsedAt = DateTime.UtcNow;
        await gated.SaveChangesAsync();

        db.FeedbackItems.Add(new FeedbackItem
        {
            WorkspaceId = workspace.Id,
            Title = "Bill",
            Description = "Looks wrong",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        });
        await gated.SaveChangesAsync();

        db.ApiKeys.Add(new ApiKey
        {
            UserId = "user",
            WorkspaceId = workspace.Id,
            Name = "second",
            KeyPrefix = "bgt_new",
            KeyHash = "def"
        });
        await Assert.ThrowsAsync<SubscriptionRequiredException>(() => gated.SaveChangesAsync());
        db.ChangeTracker.Entries<ApiKey>().Where(entry => entry.State == EntityState.Added).ToList()
            .ForEach(entry => entry.State = EntityState.Detached);

        db.Categories.Add(new Category { Name = "Blocked", Type = CategoryType.Flexible, WorkspaceId = workspace.Id });
        await Assert.ThrowsAsync<SubscriptionRequiredException>(() => gated.SaveChangesAsync());

        var adminContext = new WorkspaceContext();
        adminContext.Set(workspace.Id, "admin", isSystemAdmin: true, isWorkspaceOwner: false);
        var adminGate = new UnitOfWork(db, workspace.Id, saas, new EntitlementService(saas, adminContext, new SingleDbContextFactory(options)));
        db.ChangeTracker.Clear();
        db.SetWorkspaceContext(workspace.Id);
        db.Categories.Add(new Category { Name = "Admin", Type = CategoryType.Flexible, WorkspaceId = workspace.Id });
        await adminGate.SaveChangesAsync();
        Assert.Equal(1, await db.Categories.CountAsync(category => category.Name == "Admin"));
    }

    [Fact]
    public void CheckoutDescription_AlignsTrial_AndDoesNotSendCustomerAndEmailTogether()
    {
        var future = DateTime.UtcNow.AddDays(9);
        var described = StripeBillingGateway.DescribeCheckout(new CheckoutRequest
        {
            WorkspaceId = 4,
            OwnerEmail = "owner@example.com",
            PriceId = "price_fake_budget_saas",
            TrialEndsAt = future,
            SuccessUrl = "https://localhost/billing?checkout=success",
            CancelUrl = "https://localhost/billing?checkout=cancel"
        }, DateTime.UtcNow);

        Assert.Equal("subscription", described.Mode);
        Assert.Equal("4", described.ClientReferenceId);
        Assert.Equal(future, described.TrialEndsAt);
        Assert.Null(described.CustomerId);
        Assert.Equal("owner@example.com", described.CustomerEmail);

        var existing = StripeBillingGateway.DescribeCheckout(new CheckoutRequest
        {
            WorkspaceId = 4,
            OwnerEmail = "owner@example.com",
            ExistingCustomerId = "cus_already",
            PriceId = "price_fake_budget_saas",
            TrialEndsAt = DateTime.UtcNow.AddHours(-1),
            SuccessUrl = "https://localhost/ok",
            CancelUrl = "https://localhost/cancel"
        }, DateTime.UtcNow);

        Assert.Equal("cus_already", existing.CustomerId);
        Assert.Null(existing.CustomerEmail);
        Assert.Null(existing.TrialEndsAt);
    }

    [Fact]
    public void CheckoutDescription_OmitsTrialEnd_UnderFortyEightHours()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var under = StripeBillingGateway.DescribeCheckout(Checkout(now.AddHours(48).AddTicks(-1)), now);
        var exact = StripeBillingGateway.DescribeCheckout(Checkout(now.AddHours(48)), now);

        Assert.Null(under.TrialEndsAt);
        Assert.Equal(now.AddHours(48), exact.TrialEndsAt);
    }

    private static CheckoutRequest Checkout(DateTime? trialEnds) => new()
    {
        WorkspaceId = 4,
        OwnerEmail = "owner@example.com",
        PriceId = "price_fake_budget_saas",
        TrialEndsAt = trialEnds,
        SuccessUrl = "https://localhost/billing?checkout=success",
        CancelUrl = "https://localhost/billing?checkout=cancel"
    };

    private sealed class SingleDbContextFactory : IDbContextFactory<BudgetDbContext>
    {
        private readonly DbContextOptions<BudgetDbContext> _options;

        public SingleDbContextFactory(DbContextOptions<BudgetDbContext> options) => _options = options;

        public BudgetDbContext CreateDbContext() => new(_options);

        public Task<BudgetDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
