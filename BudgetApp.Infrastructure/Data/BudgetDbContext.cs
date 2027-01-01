using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Entities.Plaid;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Identity;
using BudgetApp.Infrastructure.Security;

namespace BudgetApp.Infrastructure.Data;

public class BudgetDbContext : IdentityDbContext<ApplicationUser>, IDataProtectionKeyContext
{
    // Plan context for query filtering
    public int? CurrentPlanId { get; private set; }

    /// <summary>
    /// Fail-closed tenancy: null means tenant query filters match nothing.
    /// </summary>
    public int? CurrentWorkspaceId { get; private set; }

    public BudgetDbContext(DbContextOptions<BudgetDbContext> options) : base(options)
    {
    }

    /// <summary>
    /// Set the active plan context for global query filters
    /// </summary>
    public void SetPlanContext(int? planId)
    {
        CurrentPlanId = planId;
    }

    public void SetWorkspaceContext(int? workspaceId)
    {
        CurrentWorkspaceId = workspaceId;
    }

    public DbSet<Workspace> Workspaces { get; set; }
    public DbSet<BudgetPlan> BudgetPlans { get; set; }
    public DbSet<Account> Accounts { get; set; }
    public DbSet<CreditCardAccount> CreditCardAccounts { get; set; }
    public DbSet<CheckingAccount> CheckingAccounts { get; set; }
    public DbSet<SavingsAccount> SavingsAccounts { get; set; }
    public DbSet<LoanAccount> LoanAccounts { get; set; }
    public DbSet<Category> Categories { get; set; }
    public DbSet<Expense> Expenses { get; set; }
    public DbSet<Income> Incomes { get; set; }
    public DbSet<Transfer> Transfers { get; set; }
    public DbSet<Transaction> Transactions { get; set; }
    public DbSet<RecurringItemException> RecurringItemExceptions { get; set; }

    // Plan overlay (diff/overlay model) entities
    public DbSet<ExpenseOverride> ExpenseOverrides { get; set; }
    public DbSet<IncomeOverride> IncomeOverrides { get; set; }
    public DbSet<TransferOverride> TransferOverrides { get; set; }
    public DbSet<AccountOverride> AccountOverrides { get; set; }

    // LEGACY Plaid tables. The in-app Plaid integration was removed; agents now submit bank data through
    // POST /bank-transactions/ingest. These mappings stay so the EF model (and the prod tables and their rows)
    // are unchanged and no dropping migration is generated. Nothing in the app reads or writes them.
    // Pantry & meal planning (not plan-scoped — see the query filter block in OnModelCreating)
    public DbSet<HouseholdMember> HouseholdMembers { get; set; }
    public DbSet<PantryItem> PantryItems { get; set; }
    public DbSet<Recipe> Recipes { get; set; }
    public DbSet<RecipeIngredient> RecipeIngredients { get; set; }

    public DbSet<PlaidItem> PlaidItems { get; set; }
    public DbSet<PlaidAccount> PlaidAccounts { get; set; }
    public DbSet<AccountPlaidMapping> AccountPlaidMappings { get; set; }

    public DbSet<ApiKey> ApiKeys { get; set; }

    public DbSet<DeviceAuthorization> DeviceAuthorizations { get; set; }

    public DbSet<BankTransaction> BankTransactions { get; set; }
    public DbSet<TransactionMatch> TransactionMatches { get; set; }
    public DbSet<ExpenseAmountHistory> ExpenseAmountHistories { get; set; }

    public DbSet<FeedbackItem> FeedbackItems { get; set; }

    public DbSet<SpendReviewDismissal> SpendReviewDismissals { get; set; }

    public DbSet<AuditEvent> AuditEvents { get; set; }

    public DbSet<ProcessedStripeEvent> ProcessedStripeEvents { get; set; }

    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure TPT (Table Per Type) inheritance
        modelBuilder.Entity<Account>()
            .UseTptMappingStrategy();

        // Account base configuration
        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Balance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Description).HasMaxLength(500);

            entity.HasMany(e => e.Transactions)
                  .WithOne(e => e.Account)
                  .HasForeignKey(e => e.AccountId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // CreditCardAccount configuration
        modelBuilder.Entity<CreditCardAccount>(entity =>
        {
            entity.Property(e => e.CreditLimit).HasColumnType("decimal(18,2)");
            entity.Property(e => e.CurrentBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.StatementBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.FixedRemaining).HasColumnType("decimal(18,2)");
            entity.Property(e => e.FlexibleRemaining).HasColumnType("decimal(18,2)");
            entity.Property(e => e.PaymentsPending).HasColumnType("decimal(18,2)");
            entity.Property(e => e.ProjectedBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Apr).HasColumnType("decimal(7,4)");
        });

        // Earned interest (percent APY). Nullable; null or 0 earns nothing.
        modelBuilder.Entity<CheckingAccount>(entity =>
        {
            entity.Property(e => e.Apy).HasColumnType("decimal(7,4)");
        });
        modelBuilder.Entity<SavingsAccount>(entity =>
        {
            entity.Property(e => e.Apy).HasColumnType("decimal(7,4)");
        });

        // LoanAccount configuration
        modelBuilder.Entity<LoanAccount>(entity =>
        {
            entity.Property(e => e.LoanBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.MonthlyPayment).HasColumnType("decimal(18,2)");
            entity.Property(e => e.InterestRate).HasColumnType("decimal(5,2)");
            entity.Property(e => e.OriginalAmount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.AccruedInterest).HasColumnType("decimal(18,2)");
            entity.Property(e => e.InterestMethod).HasMaxLength(32);

            entity.HasOne(e => e.PaymentAccount)
                  .WithMany()
                  .HasForeignKey(e => e.PaymentAccountId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // Category configuration
        modelBuilder.Entity<Category>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Type).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Color).HasMaxLength(7); // Hex color code

            entity.HasMany(e => e.Expenses)
                  .WithOne(e => e.Category)
                  .HasForeignKey(e => e.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.Incomes)
                  .WithOne(e => e.Category)
                  .HasForeignKey(e => e.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.Transfers)
                  .WithOne(e => e.Category)
                  .HasForeignKey(e => e.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(e => e.Transactions)
                  .WithOne(e => e.Category)
                  .HasForeignKey(e => e.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // Expense configuration
        modelBuilder.Entity<Expense>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.AmountPolicy).IsRequired().HasMaxLength(20).HasDefaultValue(AmountPolicies.Unset);
            entity.Property(e => e.MatchAlias).HasMaxLength(200);
            entity.Property(e => e.StartDate).IsRequired();
            entity.Property(e => e.EndDate);
            entity.Property(e => e.Frequency).HasMaxLength(20);
            entity.Property(e => e.ExpenseType).HasMaxLength(20);

            // NextDueDate is a computed property - ignore in EF Core
            entity.Ignore(e => e.NextDueDate);

            entity.HasOne(e => e.PaymentAccount)
                  .WithMany()
                  .HasForeignKey(e => e.PaymentAccountId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.Transactions)
                  .WithOne(e => e.Expense)
                  .HasForeignKey(e => e.ExpenseId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // Income configuration
        modelBuilder.Entity<Income>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.StartDate).IsRequired();
            entity.Property(e => e.EndDate);
            entity.Property(e => e.Frequency).HasMaxLength(20);

            // NextDueDate is a computed property - ignore in EF Core
            entity.Ignore(e => e.NextDueDate);

            entity.HasOne(e => e.DepositAccount)
                  .WithMany()
                  .HasForeignKey(e => e.DepositAccountId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.Transactions)
                  .WithOne(e => e.Income)
                  .HasForeignKey(e => e.IncomeId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // Transfer configuration
        modelBuilder.Entity<Transfer>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.StartDate).IsRequired();
            entity.Property(e => e.EndDate);
            entity.Property(e => e.Frequency).HasMaxLength(20);
            entity.Property(e => e.Notes).HasMaxLength(500);

            // NextDueDate is a computed property - ignore in EF Core
            entity.Ignore(e => e.NextDueDate);

            entity.HasOne(e => e.FromAccount)
                  .WithMany()
                  .HasForeignKey(e => e.FromAccountId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.ToAccount)
                  .WithMany()
                  .HasForeignKey(e => e.ToAccountId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(e => e.Transactions)
                  .WithOne(e => e.Transfer)
                  .HasForeignKey(e => e.TransferId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // Transaction configuration
        modelBuilder.Entity<Transaction>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Description).IsRequired().HasMaxLength(200);
            entity.Property(e => e.TransactionType).IsRequired().HasMaxLength(20);
            entity.Property(e => e.PaymentMethod).HasMaxLength(50);
            entity.Ignore(e => e.LoanAccountId);
            entity.Ignore(e => e.ScheduledDate);

            entity.HasOne(e => e.Account)
                  .WithMany(e => e.Transactions)
                  .HasForeignKey(e => e.AccountId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Expense)
                  .WithMany(e => e.Transactions)
                  .HasForeignKey(e => e.ExpenseId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Income)
                  .WithMany(e => e.Transactions)
                  .HasForeignKey(e => e.IncomeId)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Transfer)
                  .WithMany(e => e.Transactions)
                  .HasForeignKey(e => e.TransferId)
                  .OnDelete(DeleteBehavior.SetNull);

            // TransferPairedId is just a reference - NO cascade delete, no navigation property
            // This allows independent deletion of each side of a transfer
        });

        // PlaidItem configuration
        modelBuilder.Entity<PlaidItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ItemId).IsRequired().HasMaxLength(100);
            entity.Property(e => e.AccessToken).IsRequired().HasMaxLength(2000)
                .HasConversion(v => FieldEncryption.Protect(v), v => FieldEncryption.Unprotect(v));
            entity.Property(e => e.InstitutionId).IsRequired().HasMaxLength(100);
            entity.Property(e => e.InstitutionName).HasMaxLength(200);

            entity.HasMany(e => e.PlaidAccounts)
                  .WithOne(e => e.PlaidItem)
                  .HasForeignKey(e => e.PlaidItemId)
                  .OnDelete(DeleteBehavior.Cascade); // Delete accounts when item is deleted
        });

        // PlaidAccount configuration
        modelBuilder.Entity<PlaidAccount>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.PlaidAccountId).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.OfficialName).HasMaxLength(200);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Subtype).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Mask).HasMaxLength(10);
            entity.Property(e => e.CurrentBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.AvailableBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.CreditLimit).HasColumnType("decimal(18,2)");

            entity.HasOne(e => e.PlaidItem)
                  .WithMany(e => e.PlaidAccounts)
                  .HasForeignKey(e => e.PlaidItemId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // AccountPlaidMapping configuration
        modelBuilder.Entity<AccountPlaidMapping>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.HasOne(e => e.Account)
                  .WithMany()
                  .HasForeignKey(e => e.AccountId)
                  .OnDelete(DeleteBehavior.Cascade); // Delete mapping when account is deleted

            entity.HasOne(e => e.PlaidAccount)
                  .WithMany(e => e.AccountMappings)
                  .HasForeignKey(e => e.PlaidAccountId)
                  .OnDelete(DeleteBehavior.Cascade); // Delete mapping when plaid account is deleted

            // Ensure one-to-one mapping between Account and PlaidAccount
            entity.HasIndex(e => e.AccountId).IsUnique();
        });

        // BudgetPlan configuration (no query filter - always visible)
        modelBuilder.Entity<BudgetPlan>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(500);

            entity.HasMany(e => e.Accounts)
                  .WithOne(e => e.BudgetPlan)
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Expenses)
                  .WithOne(e => e.BudgetPlan)
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Incomes)
                  .WithOne(e => e.BudgetPlan)
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Transfers)
                  .WithOne(e => e.BudgetPlan)
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Categories)
                  .WithOne(e => e.BudgetPlan)
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.RecurringItemExceptions)
                  .WithOne()
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // RecurringItemException configuration
        modelBuilder.Entity<RecurringItemException>(entity =>
        {
            entity.Property(e => e.AmountOverride).HasColumnType("decimal(18,2)");
            entity.Ignore(e => e.IsSkip);
            entity.Ignore(e => e.IsLock);
        });

        // Plan overlay (override) configurations
        modelBuilder.Entity<ExpenseOverride>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.OverriddenFields).IsRequired().HasMaxLength(2000);

            entity.HasOne(e => e.BudgetPlan)
                  .WithMany()
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Expense)
                  .WithMany()
                  .HasForeignKey(e => e.ExpenseId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.BudgetPlanId, e.ExpenseId }).IsUnique();
        });

        modelBuilder.Entity<IncomeOverride>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.OverriddenFields).IsRequired().HasMaxLength(2000);

            entity.HasOne(e => e.BudgetPlan)
                  .WithMany()
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Income)
                  .WithMany()
                  .HasForeignKey(e => e.IncomeId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.BudgetPlanId, e.IncomeId }).IsUnique();
        });

        modelBuilder.Entity<TransferOverride>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.OverriddenFields).IsRequired().HasMaxLength(2000);

            entity.HasOne(e => e.BudgetPlan)
                  .WithMany()
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Transfer)
                  .WithMany()
                  .HasForeignKey(e => e.TransferId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.BudgetPlanId, e.TransferId }).IsUnique();
        });

        modelBuilder.Entity<AccountOverride>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Balance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.CreditLimit).HasColumnType("decimal(18,2)");
            entity.Property(e => e.CurrentBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.StatementBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.FixedRemaining).HasColumnType("decimal(18,2)");
            entity.Property(e => e.FlexibleRemaining).HasColumnType("decimal(18,2)");
            entity.Property(e => e.PaymentsPending).HasColumnType("decimal(18,2)");
            entity.Property(e => e.ProjectedBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.LoanBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.MonthlyPayment).HasColumnType("decimal(18,2)");
            entity.Property(e => e.InterestRate).HasColumnType("decimal(18,4)");
            entity.Property(e => e.Apr).HasColumnType("decimal(18,4)");
            entity.Property(e => e.Apy).HasColumnType("decimal(18,4)");
            entity.Property(e => e.OverriddenFields).IsRequired().HasMaxLength(2000);

            entity.HasOne(e => e.BudgetPlan)
                  .WithMany()
                  .HasForeignKey(e => e.BudgetPlanId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Account)
                  .WithMany()
                  .HasForeignKey(e => e.AccountId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.BudgetPlanId, e.AccountId }).IsUnique();
        });

        // ---- Pantry & meal planning ----

        modelBuilder.Entity<HouseholdMember>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.DefaultServings).HasColumnType("decimal(5,2)");
            entity.Property(e => e.Notes).HasMaxLength(500);
        });

        modelBuilder.Entity<PantryItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Unit).IsRequired().HasMaxLength(20);
            entity.Property(e => e.StoreSection).HasMaxLength(50);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.QuantityOnHand).HasColumnType("decimal(18,3)");
            entity.Property(e => e.PurchasePackSize).HasColumnType("decimal(18,3)");
            entity.Property(e => e.EstimatedPrice).HasColumnType("decimal(18,2)");
            entity.Property(e => e.ConsumptionQuantity).HasColumnType("decimal(18,3)");
            entity.Property(e => e.ConsumptionFrequency).HasMaxLength(20);

            // Derived on the fly from the counted snapshot — never stored.
            entity.Ignore(e => e.UnitPrice);
            entity.Ignore(e => e.DailyConsumptionRate);
            entity.Ignore(e => e.EffectiveCountDate);
        });

        modelBuilder.Entity<Recipe>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(150);
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.Instructions).HasMaxLength(4000);
            entity.Property(e => e.EnteredForServings).HasColumnType("decimal(5,2)");
        });

        modelBuilder.Entity<RecipeIngredient>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Quantity).HasColumnType("decimal(18,3)");
            entity.Property(e => e.Notes).HasMaxLength(200);

            // Ingredient lines belong to their recipe and die with it.
            entity.HasOne(e => e.Recipe)
                  .WithMany(r => r.Ingredients)
                  .HasForeignKey(e => e.RecipeId)
                  .OnDelete(DeleteBehavior.Cascade);

            // Restrict, not Cascade: deleting a pantry item that recipes depend on would silently
            // gut those recipes. PantryService surfaces the usage count and blocks the delete.
            entity.HasOne(e => e.PantryItem)
                  .WithMany(p => p.RecipeIngredients)
                  .HasForeignKey(e => e.PantryItemId)
                  .OnDelete(DeleteBehavior.Restrict);

            // Deliberately NO unique index on (RecipeId, PantryItemId): "1 cup flour for the dough
            // plus 2 tbsp for dusting" is a legitimate two-line recipe.
            entity.HasIndex(e => e.RecipeId);
        });

        modelBuilder.Entity<Workspace>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.OwnerUserId).HasMaxLength(450);
            entity.Property(e => e.SubscriptionStatus).IsRequired().HasMaxLength(32)
                .HasDefaultValue(SubscriptionStatuses.None);
            entity.Property(e => e.PlanCode).IsRequired().HasMaxLength(40)
                .HasDefaultValue(SubscriptionStatuses.HouseholdPlan);
            entity.Property(e => e.CancelAtPeriodEnd).HasDefaultValue(false);
            entity.Property(e => e.StripeCustomerId).HasMaxLength(255);
            entity.Property(e => e.StripeSubscriptionId).HasMaxLength(255);
            entity.Property(e => e.StripePriceId).HasMaxLength(255);

            // Filtered unique indexes are PostgreSQL-only. EF InMemory treats multiple nulls
            // as duplicates and ignores HasFilter, so the InMemory test model omits them.
            // The application also rejects a customer or subscription id that already belongs
            // to a different workspace.
            if (Database.IsNpgsql())
            {
                entity.HasIndex(e => e.StripeCustomerId)
                    .IsUnique()
                    .HasFilter("\"StripeCustomerId\" IS NOT NULL");
                entity.HasIndex(e => e.StripeSubscriptionId)
                    .IsUnique()
                    .HasFilter("\"StripeSubscriptionId\" IS NOT NULL");
            }
        });

        modelBuilder.Entity<ProcessedStripeEvent>(entity =>
        {
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).HasMaxLength(255);
            entity.Property(e => e.EventType).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Outcome).IsRequired().HasMaxLength(32);
            entity.HasIndex(e => e.WorkspaceId);
        });

        // Not workspace-scoped. There is no /api/v1 route for this table.
        modelBuilder.Entity<AuditEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EventType).IsRequired().HasMaxLength(64);
            entity.Property(e => e.ActorUserId).HasMaxLength(450);
            entity.Property(e => e.Summary).IsRequired().HasMaxLength(500);
            entity.Property(e => e.MetadataJson).HasMaxLength(2000);
            entity.Property(e => e.IpAddress).HasMaxLength(64);
            entity.HasIndex(e => e.OccurredUtc);
            entity.HasIndex(e => e.WorkspaceId);
        });

        modelBuilder.Entity<DataProtectionKey>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FriendlyName).HasMaxLength(450);
            entity.Property(e => e.Xml).IsRequired();
        });

        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.HasOne<Workspace>()
                .WithMany()
                .HasForeignKey(u => u.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // API keys are looked up by hash before a workspace filter exists, so this
        // table has no query filter. WorkspaceId on the row is what confines the key.
        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserId).IsRequired().HasMaxLength(450);
            entity.Property(e => e.CreatedByUserId).HasMaxLength(450);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.KeyPrefix).IsRequired().HasMaxLength(24);
            entity.Property(e => e.KeyHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.Scope).IsRequired().HasMaxLength(20).HasDefaultValue("Owner");
            entity.HasIndex(e => e.KeyHash).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.WorkspaceId);
            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Workspace>()
                .WithMany()
                .HasForeignKey(e => e.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Device requests are looked up by hash before a workspace exists, so this
        // table has no query filter. Nothing tenant-owned is created until approval.
        modelBuilder.Entity<DeviceAuthorization>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DeviceCodeHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.UserCodeHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.UserCodeDisplay).IsRequired().HasMaxLength(16);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(200);
            entity.Property(e => e.AgentName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.ApprovedByUserId).HasMaxLength(450);
            entity.Property(e => e.ProtectedApiKey).HasMaxLength(2000);
            entity.Property(e => e.IpAddress).HasMaxLength(64);
            entity.HasIndex(e => e.DeviceCodeHash).IsUnique();
            entity.HasIndex(e => e.UserCodeHash).IsUnique();
            entity.HasIndex(e => e.ExpiresUtc);
        });

        modelBuilder.Entity<BankTransaction>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ProviderTxnId).IsRequired().HasMaxLength(128);
            entity.Property(e => e.ProviderAccountId).IsRequired().HasMaxLength(128);
            entity.Property(e => e.PostedDate).HasColumnType("date");
            entity.Property(e => e.Amount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Name).IsRequired().HasMaxLength(2000)
                .HasConversion(v => FieldEncryption.Protect(v), v => FieldEncryption.Unprotect(v));
            entity.Property(e => e.MerchantName).HasMaxLength(1000)
                .HasConversion(v => FieldEncryption.ProtectNullable(v), v => FieldEncryption.UnprotectNullable(v));
            entity.Property(e => e.CategoryPrimary).HasMaxLength(100);
            entity.Property(e => e.CategoryDetailed).HasMaxLength(200);
            entity.HasIndex(e => new { e.WorkspaceId, e.ProviderTxnId }).IsUnique();
            entity.HasIndex(e => new { e.WorkspaceId, e.PostedDate });
            entity.HasOne(e => e.Account)
                .WithMany()
                .HasForeignKey(e => e.AccountId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TransactionMatch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ItemType).IsRequired().HasMaxLength(20);
            entity.Property(e => e.OccurrenceDate).HasColumnType("date");
            entity.Property(e => e.MatchKind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.NameScore).HasColumnType("decimal(9,4)");
            entity.Property(e => e.AmountDelta).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Note).HasMaxLength(500);
            entity.HasIndex(e => new { e.WorkspaceId, e.BankTransactionId })
                .IsUnique()
                .HasFilter("\"Status\" IN ('Applied', 'Proposed')")
                .HasDatabaseName("IX_TransactionMatches_OneActivePerTransaction");
            entity.HasIndex(e => new { e.WorkspaceId, e.ItemType, e.ItemId, e.OccurrenceDate })
                .IsUnique()
                .HasFilter("\"Status\" IN ('Applied', 'Proposed')")
                .HasDatabaseName("IX_TransactionMatches_OneActivePerOccurrence");
            entity.HasOne(e => e.BankTransaction)
                .WithMany()
                .HasForeignKey(e => e.BankTransactionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RecurringItemException>()
                .WithMany()
                .HasForeignKey(e => e.RecurringItemExceptionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ExpenseAmountHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OldAmount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.NewAmount).HasColumnType("decimal(18,2)");
            entity.Property(e => e.Source).IsRequired().HasMaxLength(30);
            entity.Property(e => e.BankTransactionIds).IsRequired().HasMaxLength(1000);
            entity.HasIndex(e => new { e.WorkspaceId, e.ExpenseId });
            entity.HasOne<Expense>()
                .WithMany()
                .HasForeignKey(e => e.ExpenseId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FeedbackItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(150);
            entity.Property(e => e.Description).IsRequired().HasMaxLength(4000);
            entity.Property(e => e.Severity).HasMaxLength(20);
            entity.Property(e => e.Context).HasMaxLength(1000);
            entity.Property(e => e.AgentName).HasMaxLength(100);
            entity.Property(e => e.SubmittedByUserId).HasMaxLength(450);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20).HasDefaultValue(FeedbackKinds.New);
            entity.Property(e => e.AdminNote).HasMaxLength(2000);
            entity.HasIndex(e => new { e.WorkspaceId, e.CreatedUtc });
        });

        modelBuilder.Entity<SpendReviewDismissal>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Kind).IsRequired().HasMaxLength(20);
            entity.Property(e => e.TargetKey).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Reason).HasMaxLength(500);
            entity.HasIndex(e => new { e.WorkspaceId, e.Kind, e.TargetKey }).IsUnique();
        });

        // Workspace FK + index on every tenant table (skip TPT subclasses; they share Account).
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            var clr = entityType.ClrType;
            if (!typeof(IWorkspaceScoped).IsAssignableFrom(clr))
                continue;
            if (entityType.BaseType != null && typeof(IWorkspaceScoped).IsAssignableFrom(entityType.BaseType.ClrType))
                continue;

            modelBuilder.Entity(clr).HasIndex("WorkspaceId");
            modelBuilder.Entity(clr)
                .HasOne(typeof(Workspace))
                .WithMany()
                .HasForeignKey("WorkspaceId")
                .OnDelete(DeleteBehavior.Restrict);
        }

        // Workspace first (fail closed), then existing plan isolation.
        // Overlay-supporting entities show real (BudgetPlanId == null) AND active-plan items.
        modelBuilder.Entity<Account>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && (e.BudgetPlanId == null || e.BudgetPlanId == CurrentPlanId));
        modelBuilder.Entity<Expense>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && (e.BudgetPlanId == null || e.BudgetPlanId == CurrentPlanId));
        modelBuilder.Entity<Income>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && (e.BudgetPlanId == null || e.BudgetPlanId == CurrentPlanId));
        modelBuilder.Entity<Transfer>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && (e.BudgetPlanId == null || e.BudgetPlanId == CurrentPlanId));
        modelBuilder.Entity<Category>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == null);

        modelBuilder.Entity<RecurringItemException>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<ExpenseOverride>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<IncomeOverride>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<TransferOverride>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<AccountOverride>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId
            && e.BudgetPlanId == CurrentPlanId);

        modelBuilder.Entity<BudgetPlan>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<Transaction>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<HouseholdMember>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<PantryItem>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<Recipe>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<RecipeIngredient>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<PlaidItem>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<PlaidAccount>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<AccountPlaidMapping>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<BankTransaction>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<TransactionMatch>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<ExpenseAmountHistory>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<FeedbackItem>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<SpendReviewDismissal>().HasQueryFilter(e =>
            CurrentWorkspaceId != null && e.WorkspaceId == CurrentWorkspaceId);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampWorkspaceId();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampWorkspaceId();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampWorkspaceId()
    {
        if (CurrentWorkspaceId is not int workspaceId)
            return;

        foreach (var entry in ChangeTracker.Entries<IWorkspaceScoped>())
        {
            if (entry.State == EntityState.Added)
            {
                // Always pin inserts to the current workspace. A deserialized import
                // (or any other caller) must not keep a foreign WorkspaceId.
                entry.Entity.WorkspaceId = workspaceId;
            }
            else if (entry.State == EntityState.Modified)
            {
                var property = entry.Property(e => e.WorkspaceId);
                if (property.CurrentValue != workspaceId)
                    property.CurrentValue = workspaceId;
            }
        }
    }
}
