using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Entities.Plaid;

namespace BudgetApp.Infrastructure.Data;

public class BudgetDbContext : DbContext
{
    // Plan context for query filtering
    public int? CurrentPlanId { get; private set; }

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

    // Plaid entities
    public DbSet<PlaidItem> PlaidItems { get; set; }
    public DbSet<PlaidAccount> PlaidAccounts { get; set; }
    public DbSet<AccountPlaidMapping> AccountPlaidMappings { get; set; }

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
        });

        // LoanAccount configuration
        modelBuilder.Entity<LoanAccount>(entity =>
        {
            entity.Property(e => e.LoanBalance).HasColumnType("decimal(18,2)");
            entity.Property(e => e.MonthlyPayment).HasColumnType("decimal(18,2)");
            entity.Property(e => e.InterestRate).HasColumnType("decimal(5,2)");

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
            entity.Property(e => e.AccessToken).IsRequired().HasMaxLength(500);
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

        // Global query filters for plan isolation
        modelBuilder.Entity<Account>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<Expense>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<Income>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<Transfer>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<Category>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
        modelBuilder.Entity<RecurringItemException>().HasQueryFilter(e => e.BudgetPlanId == CurrentPlanId);
    }
}
